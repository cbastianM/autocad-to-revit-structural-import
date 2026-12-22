using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StructImport.Core;

public static class JsonIo
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static void Write(CadModel model, string path)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(model, Options));
    }

    public static CadModel Read(string path)
    {
        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<CadModel>(json, Options)
               ?? throw new InvalidDataException("El JSON esta vacio o no es valido.");
    }
}
