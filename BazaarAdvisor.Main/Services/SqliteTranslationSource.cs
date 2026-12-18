using System.IO;
using Microsoft.Data.Sqlite;

namespace BazaarAdvisor.Main.Services;

/// <summary>
/// 게임이 받아 둔 번역 DB(LocalLow\...\prod\cache\translations\ko-KR.bytes)를 읽는다.
/// SQLite 파일이며 테이블은 translation(hash TEXT PRIMARY KEY, text TEXT).
/// 게임이 파일을 갱신하거나 잡고 있어도 문제없도록 임시 폴더에 복사본을 만들어 연다.
/// </summary>
public sealed class SqliteTranslationSource : ITranslationSource
{
    private readonly SqliteConnection _connection;
    private readonly string _copyPath;

    private SqliteTranslationSource(SqliteConnection connection, string copyPath)
    {
        _connection = connection;
        _copyPath = copyPath;
    }

    public static ITranslationSource? Open(string locale)
    {
        var path = GamePaths.TranslationDb(locale);
        if (!File.Exists(path))
            return null;
        try
        {
            var copy = Path.Combine(Path.GetTempPath(), $"BazaarAdvisor-{locale}.db");
            File.Copy(path, copy, overwrite: true);
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = copy,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            connection.Open();
            return new SqliteTranslationSource(connection, copy);
        }
        catch
        {
            return null;
        }
    }

    public string? Find(string hash)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT text FROM translation WHERE hash = $hash";
        command.Parameters.AddWithValue("$hash", hash);
        return command.ExecuteScalar() as string;
    }

    public void Dispose()
    {
        _connection.Dispose();
        try
        {
            File.Delete(_copyPath);
        }
        catch
        {
            // 다른 인스턴스가 쓰는 중이면 남겨 둔다(임시 폴더).
        }
    }
}
