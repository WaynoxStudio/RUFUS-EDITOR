using System.IO;
using System.Text.Json;
using MySqlConnector;
using RufusMapEditor.Domain.Maps;
using RufusMapEditor.LegacyCompatibility.MapData;
using RufusMapEditor.Rendering;
using RufusMapEditor.LegacyCompatibility.Database;
namespace RufusMapEditor.App.Services;
public sealed record WorldTriggerRow(int Map, int Cell, int TargetMap, int TargetCell);
public static class WorldTriggerPublisher
{
    public static async Task<string> SaveAsync(IReadOnlyList<WorldTriggerRow> rows, IReadOnlyDictionary<int,MapDocument> maps, bool requirePairs = true)
    {
        if(rows.Count < 1 || (requirePairs && (rows.Count < 2 || rows.Count % 2 != 0)) || rows.Count > 2000 || rows.Select(r=>(r.Map,r.Cell)).Distinct().Count()!=rows.Count) throw new InvalidOperationException("Se requieren conexiones de ida y vuelta sin soles duplicados.");
        foreach(var row in rows)
            if(!maps.TryGetValue(row.Map,out var source)||row.Cell<0||row.Cell>=source.Cells.Count||!TriggerArrivalPlanner.Walkable(source.Cells[row.Cell]))
                throw new InvalidOperationException("El sol de salida debe estar en una celda transitable del mapa de origen.");
        var settings = AppSettingsStore.Load().Database;
        if (!string.Equals(settings.Database, "estaticos", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("La conexión debe usar la BD estaticos confirmada del servidor.");
        await using var connection = new MySqlConnection(settings.BuildConnectionString(DatabasePasswordProtector.Unprotect(settings.PasswordProtectedBase64)));
        await connection.OpenAsync();
        // MyISAM has no rollback. Lock before checking conflicts and backing up; never REPLACE.
        await using var gate = new MySqlCommand("LOCK TABLES celdas_accion WRITE, mapas READ", connection);
        await gate.ExecuteNonQueryAsync();
        try
        {
            foreach (var map in maps.Values)
            {
                await using var readMap=new MySqlCommand("SELECT ancho,alto,mapData FROM mapas WHERE id=@m",connection);readMap.Parameters.AddWithValue("@m",map.Id);
                await using var reader=await readMap.ExecuteReaderAsync();
                if(!await reader.ReadAsync() || Convert.ToInt32(reader.GetValue(0))!=map.Width || Convert.ToInt32(reader.GetValue(1))!=map.Height || reader.GetString(2)!=MapDataCodec.EncodeMap(map.Cells.ToArray())) throw new InvalidOperationException($"El mapa {map.Id} no coincide con la BD. Guarda sus cambios y vuelve a cargarlo antes de conectar.");
            }
            foreach(var row in rows)
            {
                if(!maps.TryGetValue(row.TargetMap,out var target) || row.TargetCell<0 || row.TargetCell>=target.Cells.Count || !TriggerArrivalPlanner.Walkable(target.Cells[row.TargetCell]) || rows.Any(r=>r.Map==row.TargetMap&&r.Cell==row.TargetCell)) throw new InvalidOperationException("Llegada bloqueada o situada sobre otro sol.");
            }
            foreach (var row in rows)
            {
                await using var check = new MySqlCommand("SELECT COUNT(*) FROM celdas_accion WHERE (mapa=@m AND celda=@c) OR (mapa=@targetMap AND celda=@t)", connection);
                check.Parameters.AddWithValue("@m", row.Map); check.Parameters.AddWithValue("@c", row.Cell);
                check.Parameters.AddWithValue("@targetMap", row.TargetMap); check.Parameters.AddWithValue("@t", row.TargetCell);
                if (Convert.ToInt32(await check.ExecuteScalarAsync()) != 0) throw new InvalidOperationException($"El mapa {row.Map} tiene acciones en el sol o la llegada. No se ha sobrescrito nada.");
                await using var exists = new MySqlCommand("SELECT COUNT(*) FROM mapas WHERE id IN (@a,@b)", connection);
                exists.Parameters.AddWithValue("@a",row.Map);exists.Parameters.AddWithValue("@b",row.TargetMap);
                if (Convert.ToInt32(await exists.ExecuteScalarAsync()) != 2) throw new InvalidOperationException("Ambos mapas deben existir en la BD.");
            }
            var backup = new List<Dictionary<string,object?>>();
            await using (var read = new MySqlCommand("SELECT mapa,celda,accion,args,condicion FROM celdas_accion",connection))
            await using (var reader = await read.ExecuteReaderAsync())
                while(await reader.ReadAsync()) { var record=new Dictionary<string,object?>();for(int i=0;i<reader.FieldCount;i++) record[reader.GetName(i)]=reader.GetValue(i);backup.Add(record); }
            var folder=Path.Combine(AppSettingsStore.SettingsDirectory,"trigger-backups",DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder,"antes.json"),JsonSerializer.Serialize(backup));
            await File.WriteAllTextAsync(Path.Combine(folder,"conexiones.json"),JsonSerializer.Serialize(rows));
            var values=new List<string>();await using var insert=new MySqlCommand { Connection=connection };
            for(int i=0;i<rows.Count;i++) { var r=rows[i]; values.Add($"(@m{i},@c{i},0,@a{i},'')");insert.Parameters.AddWithValue($"@m{i}",r.Map);insert.Parameters.AddWithValue($"@c{i}",r.Cell);insert.Parameters.AddWithValue($"@a{i}",$"{r.TargetMap},{r.TargetCell}"); }
            insert.CommandText="INSERT INTO celdas_accion (mapa,celda,accion,args,condicion) VALUES "+string.Join(",",values);
            var count=await insert.ExecuteNonQueryAsync();if(count!=rows.Count)throw new InvalidOperationException("Revisar resultado de inserción; se conserva el respaldo.");
            return folder;
        }
        finally { await using var unlock=new MySqlCommand("UNLOCK TABLES",connection);await unlock.ExecuteNonQueryAsync(); }
    }
}
