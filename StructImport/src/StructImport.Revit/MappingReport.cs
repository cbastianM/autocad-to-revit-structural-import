using System.Text;

namespace StructImport.RevitAddin;

/// <summary>Resumen de lo creado y de los avisos, agrupados por categoria.</summary>
public sealed class MappingReport
{
    public Dictionary<string, int> Counts { get; } = new();

    private readonly Dictionary<string, (int Count, string Example)> groups = new();

    /// <summary>Registra un aviso agrupado por categoria; guarda un ejemplo.</summary>
    public void Warn(string category, string detail)
    {
        groups[category] = groups.TryGetValue(category, out var g)
            ? (g.Count + 1, g.Example)
            : (1, detail);
    }

    public void Count(string kind)
    {
        Counts[kind] = Counts.TryGetValue(kind, out int n) ? n + 1 : 1;
    }

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Elementos creados:");
        foreach (var kv in Counts) sb.AppendLine($"  {kv.Key}: {kv.Value}");

        if (groups.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Avisos:");
            foreach (var g in groups)
                sb.AppendLine($"  - {g.Key}: {g.Value.Count}  (ej.: {g.Value.Example})");
        }
        return sb.ToString();
    }
}
