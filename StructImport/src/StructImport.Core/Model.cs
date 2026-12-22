namespace StructImport.Core;

/// <summary>
/// Contrato JSON entre el plugin de AutoCAD (exporta) y el add-in de Revit (importa).
/// El exportador solo transcribe geometria y texto; la interpretacion ocurre en Revit.
/// </summary>
public sealed class CadModel
{
    public int SchemaVersion { get; set; } = 1;
    public string Source { get; set; } = "";
    public string Units { get; set; } = "mm";
    public List<CadEntity> Entities { get; set; } = new();
}

public sealed class CadEntity
{
    /// <summary>Identificador estable del objeto en el DWG (handle).</summary>
    public string Handle { get; set; } = "";

    /// <summary>polyline | line | circle | text</summary>
    public string Type { get; set; } = "";

    public string Layer { get; set; } = "";

    /// <summary>Solo para polilineas: si el contorno esta cerrado. Ausente en otros tipos.</summary>
    public bool? Closed { get; set; }

    /// <summary>Vertices de polilineas (en orden) o extremos de lineas.</summary>
    public List<Pt> Points { get; set; }

    /// <summary>Posicion de textos y centro de circulos.</summary>
    public Pt? Position { get; set; }

    public double? Radius { get; set; }

    public string Text { get; set; }

    public double? Height { get; set; }
}

/// <summary>Punto 2D en las unidades del dibujo.</summary>
public readonly record struct Pt(double X, double Y);
