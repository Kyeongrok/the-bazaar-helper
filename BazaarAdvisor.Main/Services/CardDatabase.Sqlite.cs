using System.Text.Json;

namespace BazaarAdvisor.Main.Services;

public sealed partial class CardDatabase
{
    /// <summary>GameData.db의 cards 표: 카드마다 JSON 한 줄. 게임이 켜져 있어도 읽도록 임시 복사본을 연다.</summary>
    partial void LoadDatabase(string path, ref bool loaded)
    {
        var copy = Path.Combine(Path.GetTempPath(), "BazaarAdvisor-GameData.db");
        File.Copy(path, copy, overwrite: true);
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
               {
                   DataSource = copy,
                   Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,
                   Pooling = false,
               }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Data FROM cards";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                using var doc = JsonDocument.Parse((byte[])reader.GetValue(0));
                AddCard(doc.RootElement);
            }
            reader.Close();
            command.CommandText = "SELECT Data FROM monsters";
            using var monsters = command.ExecuteReader();
            while (monsters.Read())
            {
                try
                {
                    using var doc = JsonDocument.Parse((byte[])monsters.GetValue(0));
                    AddMonster(doc.RootElement);
                }
                catch
                {
                }
            }
        }
        try { File.Delete(copy); } catch { }
        loaded = _byName.Count > 0;
    }
}
