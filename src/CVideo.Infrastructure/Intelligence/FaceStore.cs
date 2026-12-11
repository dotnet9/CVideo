using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>一条人脸记录:框(原图坐标)、嵌入向量、簇号、命名人物;crop 是对齐小图落盘路径。</summary>
public sealed record FaceRecord(
    long Id,
    string AssetId,
    float X, float Y, float W, float H, float Score,
    long? Cluster,
    int? PersonId,
    string Crop);

/// <summary>一个命名人物:id、名字、人脸数、代表脸(计数最大簇里 id 最小的那张)。</summary>
public sealed record PersonGroup(int Id, string Name, int FaceCount, FaceRecord? Cover);

/// <summary>
/// 人脸库:派生缓存库(DerivedCache.db)的 faces / people 表,可随时重建。
/// faces 每行一张脸(嵌入 BLOB);聚类只在 cluster 列上滚动,people 存稳定命名,
/// 重聚类后按簇内多数派回填 person_id(命名不因重扫丢失)。
/// </summary>
public sealed class FaceStore
{
    private readonly string _dbPath;

    public FaceStore(string derivedCacheDbPath) => _dbPath = derivedCacheDbPath;

    /// <summary>整张图的人脸替换写(重扫同图先清旧行)。</summary>
    public void SaveFaces(string assetId, IReadOnlyList<DetectedFace> faces)
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var transaction = connection.BeginTransaction();
        using (var clear = connection.CreateCommand())
        {
            clear.Transaction = transaction;
            clear.CommandText = "DELETE FROM faces WHERE asset_id = $id";
            clear.Parameters.AddWithValue("$id", assetId);
            clear.ExecuteNonQuery();
        }

        foreach (var face in faces)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                """
                INSERT INTO faces (asset_id, x, y, w, h, score, embedding, crop, done_at)
                VALUES ($asset, $x, $y, $w, $h, $score, $emb, $crop, $at)
                """;
            command.Parameters.AddWithValue("$asset", assetId);
            command.Parameters.AddWithValue("$x", face.X);
            command.Parameters.AddWithValue("$y", face.Y);
            command.Parameters.AddWithValue("$w", face.W);
            command.Parameters.AddWithValue("$h", face.H);
            command.Parameters.AddWithValue("$score", face.Score);
            command.Parameters.AddWithValue("$emb", ToBlob(face.Embedding));
            command.Parameters.AddWithValue("$crop", face.Crop);
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>已提过人脸的资产集(避免重复跑)。</summary>
    public HashSet<string> DoneIds()
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT asset_id FROM faces";
        using var reader = command.ExecuteReader();
        var set = new HashSet<string>();
        while (reader.Read())
        {
            set.Add(reader.GetString(0));
        }

        return set;
    }

    public int CountAll()
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM faces";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    /// <summary>资产不再可见时清掉其人脸行。</summary>
    public void DeleteByAssets(IReadOnlyList<string> assetIds)
    {
        if (assetIds.Count == 0)
        {
            return;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM faces WHERE asset_id = $id";
        var parameter = command.Parameters.Add("$id", SqliteType.Text);
        foreach (var assetId in assetIds)
        {
            parameter.Value = assetId;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>全部人脸(聚类输入):id 与嵌入向量。</summary>
    public IReadOnlyList<(long Id, float[] Embedding)> GetAllEmbeddings()
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, embedding FROM faces ORDER BY id";
        using var reader = command.ExecuteReader();
        var list = new List<(long, float[])>();
        while (reader.Read())
        {
            var blob = new byte[reader.GetBytes(1, 0, null, 0, int.MaxValue)];
            reader.GetBytes(1, 0, blob, 0, blob.Length);
            var vector = new float[blob.Length / sizeof(float)];
            Buffer.BlockCopy(blob, 0, vector, 0, vector.Length * sizeof(float));
            list.Add((reader.GetInt64(0), vector));
        }

        return list;
    }

    /// <summary>聚类结果批量落列。</summary>
    public void SetClusters(IReadOnlyList<(long FaceId, int Cluster)> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE faces SET cluster = $c WHERE id = $id";
        var id = command.Parameters.Add("$id", SqliteType.Integer);
        var cluster = command.Parameters.Add("$c", SqliteType.Integer);
        foreach (var (faceId, value) in entries)
        {
            id.Value = faceId;
            cluster.Value = value;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>重聚类后的命名回填:每簇按多数派沿用既有 person_id;已命名人物覆盖全簇。</summary>
    public void RelinkPersons()
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            UPDATE faces SET person_id = (
                SELECT majority.person_id FROM (
                    SELECT person_id, COUNT(*) AS n FROM faces f2
                    WHERE f2.cluster = faces.cluster AND f2.person_id IS NOT NULL
                    GROUP BY person_id ORDER BY n DESC LIMIT 1
                ) AS majority
            )
            WHERE person_id IS NULL
              AND cluster IS NOT NULL
              AND EXISTS (
                  SELECT 1 FROM faces f3
                  WHERE f3.cluster = faces.cluster AND f3.person_id IS NOT NULL
              );
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>命名人物列表(带人脸数与代表脸)。</summary>
    public IReadOnlyList<PersonGroup> GetPeople()
    {
        using var connection = Open();
        EnsureSchema(connection);
        var people = new List<PersonGroup>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                SELECT p.id, p.name, COUNT(f.id) FROM people p
                LEFT JOIN faces f ON f.person_id = p.id
                GROUP BY p.id, p.name ORDER BY COUNT(f.id) DESC, p.id
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                people.Add(new PersonGroup(reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2), null));
            }
        }

        for (var i = 0; i < people.Count; i++)
        {
            people[i] = people[i] with { Cover = GetCover(connection, people[i].Id) };
        }

        return people;
    }

    /// <summary>未命名簇(≥2 张才成组展示;单人簇不立组防噪)。</summary>
    public IReadOnlyList<(long Cluster, int Count, FaceRecord Cover)> GetUnnamedClusters()
    {
        using var connection = Open();
        EnsureSchema(connection);
        var clusters = new List<(long Cluster, int Count, FaceRecord Cover)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                SELECT cluster, COUNT(*) AS n FROM faces
                WHERE cluster IS NOT NULL AND person_id IS NULL
                GROUP BY cluster HAVING n >= 2 ORDER BY n DESC
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                clusters.Add((reader.GetInt64(0), reader.GetInt32(1), null!));
            }
        }

        for (var i = 0; i < clusters.Count; i++)
        {
            clusters[i] = (clusters[i].Cluster, clusters[i].Count,
                GetCover(connection, cluster: clusters[i].Cluster)!);
        }

        return clusters;
    }

    /// <summary>某人物/簇的人脸明细(人物页缩略图与点击跳转)。</summary>
    public IReadOnlyList<FaceRecord> GetFacesByPerson(int personId)
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT id, asset_id, x, y, w, h, score, cluster, person_id, crop FROM faces "
            + "WHERE person_id = $id ORDER BY score DESC";
        command.Parameters.AddWithValue("$id", personId);
        return ReadFaces(command);
    }

    public IReadOnlyList<FaceRecord> GetFacesByCluster(long cluster)
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT id, asset_id, x, y, w, h, score, cluster, person_id, crop FROM faces "
            + "WHERE cluster = $c AND person_id IS NULL ORDER BY score DESC";
        command.Parameters.AddWithValue("$c", cluster);
        return ReadFaces(command);
    }

    /// <summary>命名一个簇:建人物并把整簇人脸指过去。</summary>
    public int NameCluster(long cluster, string name)
    {
        using var connection = Open();
        EnsureSchema(connection);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO people (name, created_at) VALUES ($n, $at)";
            command.Parameters.AddWithValue("$n", name);
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            command.ExecuteNonQuery();
            command.CommandText = "SELECT last_insert_rowid()";
            var personId = Convert.ToInt32(command.ExecuteScalar());

            using var assign = connection.CreateCommand();
            assign.CommandText = "UPDATE faces SET person_id = $p WHERE cluster = $c AND person_id IS NULL";
            assign.Parameters.AddWithValue("$p", personId);
            assign.Parameters.AddWithValue("$c", cluster);
            assign.ExecuteNonQuery();
            return personId;
        }
    }

    public void RenamePerson(int personId, string name)
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE people SET name = $n WHERE id = $id";
        command.Parameters.AddWithValue("$n", name);
        command.Parameters.AddWithValue("$id", personId);
        command.ExecuteNonQuery();
    }

    /// <summary>合并人物:from 的脸全部并给 to,删除 from。</summary>
    public void MergePersons(int fromId, int toId)
    {
        if (fromId == toId)
        {
            return;
        }

        using var connection = Open();
        EnsureSchema(connection);
        using var transaction = connection.BeginTransaction();
        using (var move = connection.CreateCommand())
        {
            move.Transaction = transaction;
            move.CommandText = "UPDATE faces SET person_id = $to WHERE person_id = $from";
            move.Parameters.AddWithValue("$to", toId);
            move.Parameters.AddWithValue("$from", fromId);
            move.ExecuteNonQuery();
        }

        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM people WHERE id = $id";
            delete.Parameters.AddWithValue("$id", fromId);
            delete.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>忽略人物:删人物记录,人脸回到未命名池。</summary>
    public void DeletePerson(int personId)
    {
        using var connection = Open();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE faces SET person_id = NULL WHERE person_id = $id";
        command.Parameters.AddWithValue("$id", personId);
        command.ExecuteNonQuery();
        command.CommandText = "DELETE FROM people WHERE id = $id";
        command.ExecuteNonQuery();
    }

    private static byte[] ToBlob(float[] vector)
    {
        var blob = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, blob, 0, blob.Length);
        return blob;
    }

    private static FaceRecord? GetCover(SqliteConnection connection, int? personId = null, long? cluster = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT id, asset_id, x, y, w, h, score, cluster, person_id, crop FROM faces WHERE ";
        if (personId is { } p)
        {
            command.CommandText += "person_id = $id";
            command.Parameters.AddWithValue("$id", p);
        }
        else if (cluster is { } c)
        {
            command.CommandText += "cluster = $c AND person_id IS NULL";
            command.Parameters.AddWithValue("$c", c);
        }
        else
        {
            return null;
        }

        command.CommandText += " ORDER BY score DESC, id LIMIT 1";
        return ReadFaces(command).FirstOrDefault();
    }

    private static IReadOnlyList<FaceRecord> ReadFaces(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var list = new List<FaceRecord>();
        while (reader.Read())
        {
            list.Add(new FaceRecord(
                reader.GetInt64(0),
                reader.GetString(1),
                (float)reader.GetDouble(2),
                (float)reader.GetDouble(3),
                (float)reader.GetDouble(4),
                (float)reader.GetDouble(5),
                (float)reader.GetDouble(6),
                reader.IsDBNull(7) ? null : reader.GetInt64(7),
                reader.IsDBNull(8) ? null : reader.GetInt32(8),
                reader.IsDBNull(9) ? string.Empty : reader.GetString(9)));
        }

        return list;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL;";
        command.ExecuteNonQuery();
        return connection;
    }

    private static void EnsureSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS faces (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                asset_id  TEXT NOT NULL,
                x REAL NOT NULL, y REAL NOT NULL, w REAL NOT NULL, h REAL NOT NULL,
                score     REAL NOT NULL,
                embedding BLOB NOT NULL,
                cluster   INTEGER,
                person_id INTEGER,
                crop      TEXT,
                done_at   REAL NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_faces_asset ON faces(asset_id);
            CREATE INDEX IF NOT EXISTS idx_faces_cluster ON faces(cluster);
            CREATE TABLE IF NOT EXISTS people (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                name       TEXT NOT NULL,
                created_at REAL NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }
}

/// <summary>检测+嵌入完成的一张脸(入库前形态;嵌入为模型原始 float 向量)。</summary>
public sealed record DetectedFace(
    float X, float Y, float W, float H, float Score,
    float[] Embedding, string Crop);
