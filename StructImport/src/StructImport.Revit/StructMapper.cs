using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using StructImport.Core;

namespace StructImport.RevitAddin;

/// <summary>
/// Interpreta el JSON de AutoCAD y construye el modelo estructural.
/// - Cada planta se identifica por su sistema de ejes; sus elementos se miden desde
///   la esquina de sus ejes y se colocan en el mismo punto XY de Revit.
/// - Los tipos de columna, viga y losa se crean a partir de las etiquetas.
/// - Lo que no cumple una regla se reporta en lugar de crearse.
/// </summary>
public sealed class StructMapper
{
    // Capas (ajustar al estandar de la oficina).
    private const string ColumnLayer = "S-COL";
    private const string BeamLayer = "S-BEAM";
    private const string SlabLayer = "S-SLAB";
    private const string GridLayer = "S-GRID";
    private const string GridTextLayer = "S-GRID-TXT";

    // Reglas de forma (mm).
    private const double ColMinSide = 150, ColMaxSide = 1000;
    private const double BeamMinThin = 150, BeamMaxThin = 400, BeamMinLen = 1000;
    private const double SlabMinSide = 1000;

    // Valores por defecto cuando falta una etiqueta (mm).
    private const double DefaultBeamDepth = 500;
    private const int DefaultSlabThickness = 120;

    // Tolerancias (mm).
    private const double TagRadius = 1500;   // texto -> elemento
    private const double SnapRadius = 1000;  // extremo de viga -> columna
    private const double GridGap = 1000;     // ejes separados mas que esto son otra planta
    private const double PlanMargin = 2000;  // margen alrededor de los ejes
    private const double LevelTol = 1.0;

    private static readonly Regex LevelRx =
        new(@"N\.?\s*P\.?\s*T\.?\s*([+-]?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
    private static readonly Regex ColumnTagRx =
        new(@"^C\d+\s+(\d+)\s*[xX]\s*(\d+)", RegexOptions.IgnoreCase);
    private static readonly Regex BeamTagRx =
        new(@"^V\d+\s+(\d+)\s*[xX]\s*(\d+)", RegexOptions.IgnoreCase);
    private static readonly Regex SlabTagRx =
        new(@"^LOSA\s+e\s*=\s*(\d+)", RegexOptions.IgnoreCase);
    private static readonly Regex GridTagRx = new(@"^([A-Z]|\d+)$");

    private readonly record struct Box(double X0, double Y0, double X1, double Y1);
    private sealed record LevelTag(double ElevMm, Level Level, Pt Pos);

    private sealed class Plan
    {
        public Pt Origin;                       // esquina de los ejes (coordenadas del DWG, mm)
        public double MinX, MinY, MaxX, MaxY;   // area de la planta (DWG, mm)
        public LevelTag Level;
        public List<CadEntity> GridLines = new();
        public List<Pt> ColumnCenters = new(); // centros de columnas (DWG), para ajustar vigas
    }

    private readonly Document doc;
    private readonly MappingReport report = new();

    private List<LevelTag> levelTags = new();
    private List<CadEntity> texts = new();
    private List<CadEntity> gridTexts = new();
    private List<Plan> plans = new();

    private FamilySymbol colBase;
    private FamilySymbol beamBase;
    private FloorType floorBase;

    private readonly Dictionary<string, FamilySymbol> columnTypes = new();
    private readonly Dictionary<string, FamilySymbol> beamTypes = new();
    private readonly Dictionary<int, FloorType> floorTypes = new();

    public StructMapper(Document document)
    {
        doc = document;
    }

    public MappingReport Build(CadModel model)
    {
        if (model.Units != "mm")
        {
            report.Warn("Unidades no soportadas", $"'{model.Units}', se esperaba mm");
            return report;
        }

        texts = model.Entities
            .Where(e => e.Type == "text" && e.Position.HasValue && e.Text != null)
            .ToList();
        gridTexts = texts.Where(t => t.Layer == GridTextLayer && GridTagRx.IsMatch(t.Text.Trim())).ToList();

        levelTags = BuildLevels(texts);
        if (levelTags.Count == 0)
        {
            report.Warn("Sin textos de nivel", "no se creo ningun nivel ni elemento");
            return report;
        }

        var lines = model.Entities
            .Where(e => e.Type == "line" && e.Layer == GridLayer && e.Points is { Count: 2 })
            .ToList();
        plans = BuildPlans(lines);
        if (plans.Count == 0)
        {
            report.Warn("Sin ejes", "no se pudo identificar ninguna planta");
            return report;
        }
        foreach (var _ in plans) report.Count("Planta");

        CreateGrids(plans[0]);

        colBase = LoadBaseFamily(BuiltInCategory.OST_StructuralColumns, "M_Concrete-Rectangular-Column", "M_Concrete-Rectangular-Column.rfa");
        beamBase = LoadBaseFamily(BuiltInCategory.OST_StructuralFraming, "M_Concrete-Rectangular Beam", "M_Concrete-Rectangular Beam.rfa");
        floorBase = new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().FirstOrDefault();

        var closed = model.Entities
            .Where(e => e.Type == "polyline" && e.Closed == true && e.Points is { Count: >= 3 })
            .ToList();

        if (colBase != null)
            foreach (var e in closed.Where(e => e.Layer == ColumnLayer))
                Try($"columna {e.Handle}", () => BuildColumn(e));

        if (beamBase != null)
            foreach (var e in closed.Where(e => e.Layer == BeamLayer))
                Try($"viga {e.Handle}", () => BuildBeam(e));

        if (floorBase != null)
            foreach (var e in closed.Where(e => e.Layer == SlabLayer))
                Try($"losa {e.Handle}", () => BuildSlab(e));

        return report;
    }

    // ---- Niveles ----

    private List<LevelTag> BuildLevels(List<CadEntity> source)
    {
        var result = new List<LevelTag>();
        foreach (var t in source)
        {
            var m = LevelRx.Match(t.Text);
            if (!m.Success) continue;

            // El texto de nivel viene en metros: "N.P.T. +3.00" = 3000 mm.
            double elevM = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            Level lvl = GetOrCreateLevel(elevM * 1000.0, elevM);
            result.Add(new LevelTag(elevM * 1000.0, lvl, t.Position.Value));
        }
        return result;
    }

    private Level GetOrCreateLevel(double elevMm, double elevM)
    {
        double ft = Ft(elevMm);
        var existing = new FilteredElementCollector(doc)
            .OfClass(typeof(Level)).Cast<Level>()
            .FirstOrDefault(l => Math.Abs(l.Elevation - ft) < 1e-6);
        if (existing != null) return existing;

        Level lvl = Level.Create(doc, ft);
        string name = "N.P.T. " + elevM.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
        try { lvl.Name = name; }
        catch { /* nombre repetido: Revit conserva el nombre por defecto */ }
        report.Count("Nivel");
        return lvl;
    }

    // ---- Plantas por ejes ----

    private List<Plan> BuildPlans(List<CadEntity> lines)
    {
        var boxes = lines.Select(l => Bounds(l.Points)).ToList();
        int n = lines.Count;
        var parent = Enumerable.Range(0, n).ToArray();

        int Find(int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }
            return i;
        }

        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
                if (Overlaps(boxes[i], boxes[j], GridGap))
                    parent[Find(i)] = Find(j);

        var result = new List<Plan>();
        foreach (var group in Enumerable.Range(0, n).GroupBy(i => Find(i)))
        {
            var idx = group.ToList();
            var gridLines = idx.Select(i => lines[i]).ToList();

            var xs = new List<double>();
            var ys = new List<double>();
            foreach (var l in gridLines)
            {
                Pt a = l.Points[0], b = l.Points[1];
                if (Math.Abs(a.X - b.X) < 1) xs.Add(a.X);
                else if (Math.Abs(a.Y - b.Y) < 1) ys.Add(a.Y);
            }
            if (xs.Count == 0 || ys.Count == 0) continue;

            Box gb = new(
                idx.Min(i => boxes[i].X0), idx.Min(i => boxes[i].Y0),
                idx.Max(i => boxes[i].X1), idx.Max(i => boxes[i].Y1));
            Pt center = new((gb.X0 + gb.X1) / 2, (gb.Y0 + gb.Y1) / 2);

            LevelTag lvl = levelTags.OrderBy(t => Dist(t.Pos.X, t.Pos.Y, center.X, center.Y)).First();

            result.Add(new Plan
            {
                Origin = new Pt(xs.Min(), ys.Min()),
                MinX = gb.X0 - PlanMargin, MinY = gb.Y0 - PlanMargin,
                MaxX = gb.X1 + PlanMargin, MaxY = gb.Y1 + PlanMargin,
                Level = lvl,
                GridLines = gridLines
            });
        }
        return result.OrderBy(p => p.Level.ElevMm).ToList();
    }

    private Plan PlanOf(double x, double y) =>
        plans.FirstOrDefault(p => x >= p.MinX && x <= p.MaxX && y >= p.MinY && y <= p.MaxY);

    // ---- Ejes de Revit ----

    private void CreateGrids(Plan plan)
    {
        foreach (var l in plan.GridLines)
        {
            Pt a = l.Points[0], b = l.Points[1];
            bool vertical = Math.Abs(a.X - b.X) < 1;

            // La burbuja del eje esta junto al extremo inferior (verticales) o izquierdo (horizontales).
            Pt anchor = vertical
                ? new Pt(a.X, Math.Min(a.Y, b.Y))
                : new Pt(Math.Min(a.X, b.X), a.Y);
            string name = NearestText(gridTexts, anchor.X, anchor.Y, 1000)?.Text.Trim();

            try
            {
                Line line = Line.CreateBound(LocalXYZ(plan, a.X, a.Y, 0), LocalXYZ(plan, b.X, b.Y, 0));
                Grid grid = Grid.Create(doc, line);
                if (!string.IsNullOrEmpty(name))
                {
                    try { grid.Name = name; }
                    catch { /* nombre repetido */ }
                }
                report.Count("Eje");
            }
            catch (Exception ex)
            {
                report.Warn("Eje no creado", ex.Message);
            }
        }
    }

    // ---- Columnas ----

    private void BuildColumn(CadEntity e)
    {
        var box = Bounds(e.Points);
        double w = box.X1 - box.X0, h = box.Y1 - box.Y0;
        if (Math.Min(w, h) < ColMinSide || Math.Max(w, h) > ColMaxSide)
        {
            report.Warn("Columna descartada por tamaño", $"{e.Handle}: {w:0}x{h:0} mm");
            return;
        }

        double cx = (box.X0 + box.X1) / 2, cy = (box.Y0 + box.Y1) / 2;
        Plan plan = PlanOf(cx, cy);
        if (plan == null)
        {
            report.Warn("Elemento fuera de planta", $"columna {e.Handle}");
            return;
        }

        // Seccion: de la etiqueta (cm -> mm); si no hay etiqueta, la medida del dibujo.
        double b = w, d = h;
        string mark = null;
        var tag = NearestText(texts.Where(t => ColumnTagRx.IsMatch(t.Text)), cx, cy, TagRadius);
        if (tag != null)
        {
            var m = ColumnTagRx.Match(tag.Text);
            b = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 10;
            d = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 10;
            mark = tag.Text.Trim();
        }
        else
        {
            report.Warn("Columna sin etiqueta", $"{e.Handle}: se usa la medida del dibujo");
        }

        FamilySymbol sym = ColumnSymbol(b, d);
        if (sym == null) return;

        // La columna sostiene el piso de su planta: va desde el nivel inferior hasta el nivel de la planta.
        LevelTag below = levelTags
            .Where(t => t.ElevMm < plan.Level.ElevMm - LevelTol)
            .OrderByDescending(t => t.ElevMm)
            .FirstOrDefault();
        LevelTag baseLevel = below ?? plan.Level;

        FamilyInstance col = doc.Create.NewFamilyInstance(
            LocalXYZ(plan, cx, cy, baseLevel.Level.Elevation),
            sym, baseLevel.Level, StructuralType.Column);

        if (below != null)
        {
            col.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_PARAM)?.Set(plan.Level.Level.Id);
            col.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM)?.Set(0.0);
        }
        else
        {
            report.Warn("Columna sin nivel inferior", $"planta en {plan.Level.ElevMm:0} mm; queda desde ese nivel");
        }

        // La etiqueta va en Comments: Mark debe ser unico por elemento.
        if (mark != null) col.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(mark);
        plan.ColumnCenters.Add(new Pt(cx, cy));
        report.Count("Columna");
    }

    // ---- Vigas ----

    private void BuildBeam(CadEntity e)
    {
        var box = Bounds(e.Points);
        double w = box.X1 - box.X0, h = box.Y1 - box.Y0;
        double thin = Math.Min(w, h), len = Math.Max(w, h);
        if (thin < BeamMinThin || thin > BeamMaxThin || len < BeamMinLen)
        {
            report.Warn("Viga descartada por tamaño", $"{e.Handle}: {w:0}x{h:0} mm");
            return;
        }

        double cx = (box.X0 + box.X1) / 2, cy = (box.Y0 + box.Y1) / 2;
        Plan plan = PlanOf(cx, cy);
        if (plan == null)
        {
            report.Warn("Elemento fuera de planta", $"viga {e.Handle}");
            return;
        }

        // Seccion: de la etiqueta (cm -> mm); si no hay etiqueta, ancho del dibujo y peralte por defecto.
        double width = thin, depth = DefaultBeamDepth;
        var tag = NearestText(texts.Where(t => BeamTagRx.IsMatch(t.Text)), cx, cy, TagRadius);
        if (tag != null)
        {
            var m = BeamTagRx.Match(tag.Text);
            width = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 10;
            depth = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 10;
        }
        else
        {
            report.Warn("Viga sin etiqueta", $"{e.Handle}: peralte de {DefaultBeamDepth:0} mm");
        }

        // Eje de la viga: de la cara de una columna al de la siguiente, ajustado a los centros de columna.
        Pt a, b;
        if (w >= h)
        {
            a = new Pt(box.X0, cy);
            b = new Pt(box.X1, cy);
        }
        else
        {
            a = new Pt(cx, box.Y0);
            b = new Pt(cx, box.Y1);
        }
        a = SnapToColumn(plan, a);
        b = SnapToColumn(plan, b);
        if (Dist(a.X, a.Y, b.X, b.Y) < 1) return;

        FamilySymbol sym = BeamSymbol(width, depth);
        if (sym == null) return;

        double z = plan.Level.Level.Elevation;
        Line line = Line.CreateBound(LocalXYZ(plan, a.X, a.Y, z), LocalXYZ(plan, b.X, b.Y, z));
        doc.Create.NewFamilyInstance(line, sym, plan.Level.Level, StructuralType.Beam);
        report.Count("Viga");
    }

    // ---- Losas ----

    private void BuildSlab(CadEntity e)
    {
        var box = Bounds(e.Points);
        if (Math.Min(box.X1 - box.X0, box.Y1 - box.Y0) < SlabMinSide)
        {
            report.Warn("Losa descartada por espesor", $"{e.Handle}: posible corte o alzado");
            return;
        }

        double cx = (box.X0 + box.X1) / 2, cy = (box.Y0 + box.Y1) / 2;
        Plan plan = PlanOf(cx, cy);
        if (plan == null)
        {
            report.Warn("Elemento fuera de planta", $"losa {e.Handle}");
            return;
        }

        // Espesor: etiqueta "LOSA e=12" (cm) dentro de la losa.
        int thickness = DefaultSlabThickness;
        var tag = texts.FirstOrDefault(t =>
            SlabTagRx.IsMatch(t.Text) &&
            t.Position.Value.X >= box.X0 && t.Position.Value.X <= box.X1 &&
            t.Position.Value.Y >= box.Y0 && t.Position.Value.Y <= box.Y1);
        if (tag != null)
        {
            thickness = int.Parse(SlabTagRx.Match(tag.Text).Groups[1].Value, CultureInfo.InvariantCulture) * 10;
        }
        else
        {
            report.Warn("Losa sin etiqueta de espesor", $"se usa {DefaultSlabThickness} mm");
        }

        FloorType type = SlabType(thickness);
        if (type == null) return;

        var pts = e.Points.ToList();
        if (pts.Count > 1 && pts[0] == pts[^1]) pts.RemoveAt(pts.Count - 1);

        double z = plan.Level.Level.Elevation;
        var loop = new CurveLoop();
        for (int i = 0; i < pts.Count; i++)
        {
            Pt a = pts[i], b = pts[(i + 1) % pts.Count];
            loop.Append(Line.CreateBound(LocalXYZ(plan, a.X, a.Y, z), LocalXYZ(plan, b.X, b.Y, z)));
        }

        Floor.Create(doc, new List<CurveLoop> { loop }, type.Id, plan.Level.Level.Id);
        report.Count("Losa");
    }

    // ---- Familias y tipos ----

    private FamilySymbol LoadBaseFamily(BuiltInCategory cat, string familyName, string rfaName)
    {
        var sym = FindSymbol(cat, familyName);
        if (sym == null)
        {
            string path = FindLibraryFile(rfaName);
            if (path == null)
            {
                report.Warn("Familia no encontrada", rfaName);
                return null;
            }
            doc.LoadFamily(path, out _);
            sym = FindSymbol(cat, familyName);
        }
        if (sym != null && !sym.IsActive) sym.Activate();
        return sym;
    }

    private FamilySymbol FindSymbol(BuiltInCategory cat, string familyName) =>
        new FilteredElementCollector(doc)
            .OfCategory(cat).OfClass(typeof(FamilySymbol))
            .Cast<FamilySymbol>()
            .FirstOrDefault(s => s.FamilyName == familyName);

    private string FindLibraryFile(string fileName)
    {
        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Autodesk", "RVT " + doc.Application.VersionNumber, "Libraries");
        if (!Directory.Exists(root)) return null;
        try
        {
            return Directory.EnumerateFiles(root, fileName, SearchOption.AllDirectories).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private FamilySymbol ColumnSymbol(double bMm, double dMm)
    {
        string key = $"{bMm:0}x{dMm:0}";
        if (columnTypes.TryGetValue(key, out var s)) return s;
        s = DuplicateSymbol(colBase, key, bMm, dMm);
        if (s != null) columnTypes[key] = s;
        return s;
    }

    private FamilySymbol BeamSymbol(double bMm, double hMm)
    {
        string key = $"{bMm:0}x{hMm:0}";
        if (beamTypes.TryGetValue(key, out var s)) return s;
        s = DuplicateSymbol(beamBase, key, bMm, hMm);
        if (s != null) beamTypes[key] = s;
        return s;
    }

    private FamilySymbol DuplicateSymbol(FamilySymbol baseSym, string name, double bMm, double hMm)
    {
        var existing = new FilteredElementCollector(doc)
            .OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
            .FirstOrDefault(s => s.FamilyName == baseSym.FamilyName && s.Name == name);
        if (existing != null)
        {
            if (!existing.IsActive) existing.Activate();
            return existing;
        }

        var dup = baseSym.Duplicate(name) as FamilySymbol;
        if (dup == null) return null;
        SetLength(dup, "b", bMm);
        SetLength(dup, "h", hMm);
        if (!dup.IsActive) dup.Activate();
        report.Count("Tipo " + baseSym.FamilyName + " " + name);
        return dup;
    }

    private void SetLength(FamilySymbol sym, string parameter, double mm)
    {
        Parameter p = sym.LookupParameter(parameter);
        if (p == null)
        {
            report.Warn("Parametro no encontrado", $"'{parameter}' en {sym.FamilyName}");
            return;
        }
        p.Set(Ft(mm));
    }

    private FloorType SlabType(int thicknessMm)
    {
        if (floorTypes.TryGetValue(thicknessMm, out var existing)) return existing;

        string name = $"Losa {thicknessMm} mm";
        var type = new FilteredElementCollector(doc)
            .OfClass(typeof(FloorType)).Cast<FloorType>()
            .FirstOrDefault(t => t.Name == name);
        if (type == null)
        {
            type = floorBase.Duplicate(name) as FloorType;
            if (type == null) return null;

            CompoundStructure cs = type.GetCompoundStructure();
            if (cs != null)
            {
                cs.SetLayerWidth(cs.GetFirstCoreLayerIndex(), Ft(thicknessMm));
                type.SetCompoundStructure(cs);
            }
            report.Count("Tipo Losa " + thicknessMm + " mm");
        }

        floorTypes[thicknessMm] = type;
        return type;
    }

    // ---- Utilidades ----

    private static Pt SnapToColumn(Plan plan, Pt p)
    {
        Pt best = p;
        double bestD = SnapRadius;
        foreach (var c in plan.ColumnCenters)
        {
            double d = Dist(c.X, c.Y, p.X, p.Y);
            if (d <= bestD)
            {
                bestD = d;
                best = c;
            }
        }
        return best;
    }

    private static CadEntity NearestText(IEnumerable<CadEntity> source, double x, double y, double radius)
    {
        CadEntity best = null;
        double bestD = double.MaxValue;
        foreach (var t in source)
        {
            double d = Dist(t.Position.Value.X, t.Position.Value.Y, x, y);
            if (d < bestD)
            {
                bestD = d;
                best = t;
            }
        }
        return best != null && bestD <= radius ? best : null;
    }

    private void Try(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { report.Warn("Error al crear elemento", $"{what}: {ex.Message}"); }
    }

    private static Box Bounds(List<Pt> pts) =>
        new(pts.Min(p => p.X), pts.Min(p => p.Y), pts.Max(p => p.X), pts.Max(p => p.Y));

    private static bool Overlaps(Box a, Box b, double gap) =>
        a.X0 <= b.X1 + gap && b.X0 <= a.X1 + gap && a.Y0 <= b.Y1 + gap && b.Y0 <= a.Y1 + gap;

    private static XYZ LocalXYZ(Plan plan, double x, double y, double z) =>
        new(Ft(x - plan.Origin.X), Ft(y - plan.Origin.Y), z);

    private static double Dist(double ax, double ay, double bx, double by) =>
        Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));

    private static double Ft(double mm) =>
        UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
}
