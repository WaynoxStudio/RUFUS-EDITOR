using MySqlConnector;
using RufusMapEditor.LegacyCompatibility.World;

namespace RufusMapEditor.LegacyCompatibility.Database;

public static class WorldEdgeConnectionStore
{
    public const string CreateTableSql = """
        CREATE TABLE IF NOT EXISTS rufus_map_edges (
            map_id SMALLINT NOT NULL,
            direction TINYINT UNSIGNED NOT NULL,
            neighbor_id SMALLINT NOT NULL,
            world_id VARCHAR(80) NOT NULL,
            PRIMARY KEY (map_id, direction),
            KEY world_edges (world_id)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
        """;

    public static async Task SaveAsync(DatabaseSettings settings, string password, WorldEdgePlan plan)
    {
        if (!string.Equals(settings.Database, "estaticos", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(settings.Table, "mapas", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Selecciona la conexión estaticos.mapas del destino.");
        Validate(plan);
        await using var connection = new MySqlConnection(settings.BuildConnectionString(password));
        await connection.OpenAsync();
        await using (var create = new MySqlCommand(CreateTableSql, connection))
            await create.ExecuteNonQueryAsync();
        await using var gate = new MySqlCommand("SELECT GET_LOCK('rufus_map_edges_publish',10)", connection);
        if (Convert.ToInt32(await gate.ExecuteScalarAsync()) != 1)
            throw new InvalidOperationException("Otra publicación de conexiones está en curso. Vuelve a intentarlo.");
        try
        {
            await using var transaction = await connection.BeginTransactionAsync();
            if (plan.Maps.Count > 0)
            {
                var expected = plan.Maps.ToDictionary(map => map.MapId);
                await using var read = new MySqlCommand { Connection = connection, Transaction = transaction };
                var parameters = new List<string>();
                for (var i = 0; i < plan.Maps.Count; i++)
                {
                    parameters.Add($"@id{i}");
                    read.Parameters.AddWithValue($"@id{i}", plan.Maps[i].MapId);
                }
                read.CommandText = "SELECT id,X,Y,ancho,alto,outDoor,mapData FROM mapas WHERE id IN (" + string.Join(',', parameters) + ")";
                await using var reader = await read.ExecuteReaderAsync();
                var found = 0;
                while (await reader.ReadAsync())
                {
                    var map = expected[Convert.ToInt32(reader.GetValue(0))];
                    if (Convert.ToInt32(reader.GetValue(1)) != map.X || Convert.ToInt32(reader.GetValue(2)) != map.Y ||
                        Convert.ToInt32(reader.GetValue(3)) != map.Width || Convert.ToInt32(reader.GetValue(4)) != map.Height ||
                        !Convert.ToBoolean(reader.GetValue(5)) || reader.GetString(6) != map.MapData)
                        throw new InvalidOperationException($"Publica primero el mapa {map.MapId} con sus coordenadas, celdas y estado exterior actuales, y vuelve a revisar las conexiones.");
                    found++;
                }
                if (found != expected.Count)
                    throw new InvalidOperationException("Publica primero todos los mapas seleccionados en la BD de destino.");
            }
            var selected = plan.Maps.Select(m => m.MapId).ToHashSet();
            await using (var read = new MySqlCommand("SELECT map_id,world_id FROM rufus_map_edges FOR UPDATE", connection, transaction))
            await using (var reader = await read.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var id = reader.GetInt16(0);
                    var owner = reader.GetString(1);
                    if (selected.Contains(id) && owner != plan.WorldId && owner != "pilot-local-545")
                        throw new InvalidOperationException($"El mapa {id} ya tiene conexiones administradas por otro mundo.");
                }
            }
            await using (var delete = new MySqlCommand("DELETE FROM rufus_map_edges WHERE world_id=@world", connection, transaction))
            {
                delete.Parameters.AddWithValue("@world", plan.WorldId);
                await delete.ExecuteNonQueryAsync();
            }
            if (plan.Maps.Count > 0)
            {
                await using var removePilot = new MySqlCommand { Connection = connection, Transaction = transaction };
                var parameters = new List<string>();
                for (var i = 0; i < plan.Maps.Count; i++)
                {
                    parameters.Add($"@id{i}");
                    removePilot.Parameters.AddWithValue($"@id{i}", plan.Maps[i].MapId);
                }
                removePilot.CommandText = "DELETE FROM rufus_map_edges WHERE world_id='pilot-local-545' AND map_id IN (" + string.Join(',', parameters) + ")";
                await removePilot.ExecuteNonQueryAsync();
            }
            foreach (var batch in plan.Links.Chunk(500))
            {
                await using var insert = new MySqlCommand { Connection = connection, Transaction = transaction };
                var values = new List<string>();
                for (var i = 0; i < batch.Length; i++)
                {
                    var link = batch[i];
                    values.Add($"(@m{i},@d{i},@n{i},@world)");
                    insert.Parameters.AddWithValue($"@m{i}", link.MapId);
                    insert.Parameters.AddWithValue($"@d{i}", link.Direction);
                    insert.Parameters.AddWithValue($"@n{i}", link.NeighborId);
                }
                insert.Parameters.AddWithValue("@world", plan.WorldId);
                insert.CommandText = "INSERT INTO rufus_map_edges (map_id,direction,neighbor_id,world_id) VALUES " + string.Join(',', values);
                await insert.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync();
        }
        finally
        {
            await using var release = new MySqlCommand("SELECT RELEASE_LOCK('rufus_map_edges_publish')", connection);
            await release.ExecuteScalarAsync();
        }
    }

    private static void Validate(WorldEdgePlan plan)
    {
        if (string.IsNullOrWhiteSpace(plan.WorldId) || plan.WorldId.Length > 80)
            throw new InvalidOperationException("El mundo necesita un identificador válido.");
        var maps = plan.Maps.ToDictionary(m => m.MapId);
        var links = plan.Links.ToDictionary(l => (l.MapId, l.Direction));
        foreach (var link in plan.Links)
        {
            if (link.Direction is < 0 or > 3 || !maps.TryGetValue(link.MapId, out var source) ||
                !maps.TryGetValue(link.NeighborId, out var target) ||
                !links.TryGetValue((link.NeighborId, (link.Direction + 2) % 4), out var reverse) || reverse.NeighborId != link.MapId)
                throw new InvalidOperationException("Las conexiones necesitan una vuelta válida entre los mapas seleccionados.");
            var dx = link.Direction == 1 ? 1 : link.Direction == 3 ? -1 : 0;
            var dy = link.Direction == 2 ? 1 : link.Direction == 0 ? -1 : 0;
            if (target.X != source.X + dx || target.Y != source.Y + dy)
                throw new InvalidOperationException("Las coordenadas del vecino no coinciden con el borde.");
        }
    }
}
