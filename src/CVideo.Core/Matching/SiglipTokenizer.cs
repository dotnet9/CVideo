using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace CVideo.Core.Matching;

/// <summary>
/// SigLIP 2 的 Gemma BPE 分词器(256k 词表):词表与合并规则是紧凑二进制,
/// 运行时只读映射;分词 = 空格转 ▁ 按字符切 + 贪心最低 rank 合并 + 字节回退。
/// </summary>
public sealed class SiglipTokenizer
{
    private const uint VocabMagic = 0x4C564F43; // "COVL"
    private const uint MergesMagic = 0x4C564D47; // "MGML"

    private readonly string[] _tokens;
    private readonly Dictionary<string, int> _ids;
    private readonly ulong[] _mergeHashes;
    private readonly uint[] _mergeRanks;

    private SiglipTokenizer(
        int padId, int eosId, int unkId, int maxLength,
        string[] tokens, Dictionary<string, int> ids,
        ulong[] mergeHashes, uint[] mergeRanks)
    {
        PadId = padId;
        EosId = eosId;
        UnkId = unkId;
        MaxLength = maxLength;
        _tokens = tokens;
        _ids = ids;
        _mergeHashes = mergeHashes;
        _mergeRanks = mergeRanks;
    }

    public int PadId { get; }

    public int EosId { get; }

    public int UnkId { get; }

    public int MaxLength { get; }

    /// <summary>词表大小;合法 ID 范围 [0, VocabSize)。</summary>
    public int VocabSize => _tokens.Length;

    /// <summary>查词元 ID;不存在返回 null。</summary>
    public int? IdOf(string token) => _ids.TryGetValue(token, out var id) ? id : null;

    /// <summary>从目录加载 tokenizer_meta.json / tokenizer_vocab.bin / tokenizer_merges.bin。</summary>
    public static SiglipTokenizer Load(string directory)
    {
        var meta = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            File.ReadAllText(Path.Combine(directory, "tokenizer_meta.json")))
            ?? throw new InvalidDataException("tokenizer_meta.json 无法解析");

        using var vocabStream = File.OpenRead(Path.Combine(directory, "tokenizer_vocab.bin"));
        var (tokens, ids) = ReadVocab(vocabStream);

        using var mergesStream = File.OpenRead(Path.Combine(directory, "tokenizer_merges.bin"));
        var (hashes, ranks) = ReadMerges(mergesStream);

        return new SiglipTokenizer(
            meta.TryGetValue("pad", out var pad) ? pad.GetInt32() : 0,
            meta.TryGetValue("eos", out var eos) ? eos.GetInt32() : 1,
            meta.TryGetValue("unk", out var unk) ? unk.GetInt32() : 3,
            meta.TryGetValue("maxLength", out var max) ? max.GetInt32() : 64,
            tokens, ids, hashes, ranks);
    }

    /// <summary>分词并补齐到固定长度:尾部 eos,其余 pad。</summary>
    public int[] Encode(string text, int? maxLength = null)
    {
        var limit = Math.Min(maxLength ?? MaxLength, MaxLength);
        var pieces = SymbolPieces(text);
        pieces = Merge(pieces);

        var result = new List<int>(limit);
        foreach (var piece in pieces)
        {
            if (result.Count >= limit - 1)
            {
                break;
            }

            if (_ids.TryGetValue(piece, out var id))
            {
                result.Add(id);
            }
            else
            {
                // 未登录字符按 UTF-8 字节回退 <0xXX>。
                foreach (var b in Encoding.UTF8.GetBytes(piece))
                {
                    if (result.Count >= limit - 1)
                    {
                        break;
                    }

                    result.Add(_ids.TryGetValue($"<0x{b:X2}>", out var byteId) ? byteId : UnkId);
                }
            }
        }

        result.Add(EosId);
        while (result.Count < limit)
        {
            result.Add(PadId);
        }

        return result.ToArray();
    }

    /// <summary>空格替换为 ▁ 后按 Unicode 标量切分,与官方 pre-tokenizer 等价。</summary>
    private static string[] SymbolPieces(string text)
    {
        var replaced = text.Replace(" ", "▁");
        var pieces = new string[replaced.Length];
        for (var i = 0; i < replaced.Length; i++)
        {
            pieces[i] = replaced[i].ToString();
        }

        return pieces;
    }

    private string[] Merge(string[] input)
    {
        if (input.Length <= 1)
        {
            return input;
        }

        var pieces = input;
        while (pieces.Length > 1)
        {
            uint bestRank = uint.MaxValue;
            var bestIndex = -1;
            for (var i = 0; i < pieces.Length - 1; i++)
            {
                var rank = MergeRank(pieces[i], pieces[i + 1]);
                if (rank.HasValue && rank.Value < bestRank)
                {
                    bestRank = rank.Value;
                    bestIndex = i;
                }
            }

            if (bestIndex < 0)
            {
                break;
            }

            var left = pieces[bestIndex];
            var right = pieces[bestIndex + 1];
            var merged = new List<string>(pieces.Length);
            for (var i = 0; i < pieces.Length;)
            {
                if (i < pieces.Length - 1 && pieces[i] == left && pieces[i + 1] == right)
                {
                    merged.Add(left + right);
                    i += 2;
                }
                else
                {
                    merged.Add(pieces[i]);
                    i++;
                }
            }

            pieces = merged.ToArray();
        }

        return pieces;
    }

    private uint? MergeRank(string a, string b)
    {
        var hash = PairHash(a, b);
        var low = 0;
        var high = _mergeHashes.Length - 1;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            if (_mergeHashes[mid] == hash)
            {
                return _mergeRanks[mid];
            }

            if (_mergeHashes[mid] < hash)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return null;
    }

    /// <summary>FNV-1a 64:a 的 UTF-8 字节 + 0x01 分隔 + b 的 UTF-8 字节。</summary>
    private static ulong PairHash(string a, string b)
    {
        ulong hash = 14695981039346656037;
        foreach (var b1 in Encoding.UTF8.GetBytes(a))
        {
            hash ^= b1;
            hash *= 1099511628211;
        }

        hash ^= 0x01;
        hash *= 1099511628211;
        foreach (var b2 in Encoding.UTF8.GetBytes(b))
        {
            hash ^= b2;
            hash *= 1099511628211;
        }

        return hash;
    }

    private static (string[] Tokens, Dictionary<string, int> Ids) ReadVocab(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var magic = reader.ReadUInt32();
        if (magic != VocabMagic)
        {
            throw new InvalidDataException("词表魔数不符。");
        }

        var count = reader.ReadUInt32();
        var tokens = new string[count];
        var ids = new Dictionary<string, int>((int)count);
        for (var i = 0; i < count; i++)
        {
            var length = reader.ReadUInt16();
            var token = Encoding.UTF8.GetString(reader.ReadBytes(length));
            tokens[i] = token;
            ids[token] = i;
        }

        return (tokens, ids);
    }

    private static (ulong[] Hashes, uint[] Ranks) ReadMerges(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var magic = reader.ReadUInt32();
        if (magic != MergesMagic)
        {
            throw new InvalidDataException("合并表魔数不符。");
        }

        var count = reader.ReadUInt32();
        var hashes = new ulong[count];
        var ranks = new uint[count];
        for (var i = 0; i < count; i++)
        {
            hashes[i] = reader.ReadUInt64();
            ranks[i] = reader.ReadUInt32();
        }

        return (hashes, ranks);
    }
}
