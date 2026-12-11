namespace CVideo.Shell.ViewModels.Ai.Input;

/// <summary>
/// 输入历史(最多 50 条):↑ 逐条翻向更早,↓ 翻回更新;
/// 第一次 ↑ 先把手头的草稿存起来,翻回尽头时把草稿还回去。只管翻查,不碰输入框——翻到哪一句交给调用方。
/// </summary>
internal sealed class AiInputHistory
{
    private const int Capacity = 50;

    private readonly List<string> _entries = [];
    private int _index = -1;
    private string _draftBeforeBrowsing = string.Empty;

    /// <summary>记下一句发出去的话(并结束翻查)。</summary>
    public void Record(string text)
    {
        _index = -1;
        _draftBeforeBrowsing = string.Empty;
        _entries.Add(text);
        if (_entries.Count > Capacity)
        {
            _entries.RemoveAt(0);
        }
    }

    /// <summary>
    /// 翻一条(direction 小于 0 往早、不小于 0 往新):返回该放进输入框的文字;
    /// 没有历史、或没在翻查时往新翻,返回 null(输入框不动)。
    /// </summary>
    public string? Browse(int direction, string draft)
    {
        if (_entries.Count == 0)
        {
            return null;
        }

        if (_index < 0)
        {
            if (direction >= 0)
            {
                return null;
            }

            _draftBeforeBrowsing = draft;
            _index = _entries.Count - 1;
        }
        else
        {
            _index += direction;
            if (_index < 0)
            {
                _index = 0;
            }
            else if (_index >= _entries.Count)
            {
                _index = -1;
                return _draftBeforeBrowsing; // 翻出了最近一条:回到手头的草稿
            }
        }

        return _entries[_index];
    }
}
