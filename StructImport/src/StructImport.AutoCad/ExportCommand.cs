using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using StructImport.Core;

[assembly: CommandClass(typeof(StructImport.AutoCadPlugin.ExportCommand))]

namespace StructImport.AutoCadPlugin;

/// <summary>
/// Comando EXPORTSTRUCT: vuelca el espacio modelo del DWG activo a un JSON
/// junto al archivo (mismo nombre, extension .json). No interpreta el dibujo.
/// </summary>
public class ExportCommand
{
    [CommandMethod("EXPORTSTRUCT")]
    public void ExportStruct()
    {
        Document doc = Application.DocumentManager.MdiActiveDocument;
        Editor ed = doc.Editor;
        Database db = doc.Database;

        if (string.IsNullOrEmpty(db.Filename))
        {
            ed.WriteMessage("\nGuarda el dibujo antes de exportar (EXPORTSTRUCT necesita una ruta).\n");
            return;
        }

        var model = new CadModel
        {
            Source = Path.GetFileName(db.Filename),
            Units = db.Insunits == UnitsValue.Millimeters ? "mm" : db.Insunits.ToString()
        };

        using (Transaction tr = db.TransactionManager.StartTransaction())
        {
            var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);

            foreach (ObjectId id in ms)
            {
                var ent = tr.GetObject(id, OpenMode.ForRead) as Autodesk.AutoCAD.DatabaseServices.Entity;
                if (ent == null) continue;

                string handle = ent.Handle.ToString();
                string layer = ent.Layer;

                switch (ent)
                {
                    case Polyline pl:
                        var pts = new List<Pt>();
                        for (int i = 0; i < pl.NumberOfVertices; i++)
                        {
                            Point2d p = pl.GetPoint2dAt(i);
                            pts.Add(new Pt(p.X, p.Y));
                        }
                        model.Entities.Add(new CadEntity
                        {
                            Handle = handle, Type = "polyline", Layer = layer,
                            Closed = pl.Closed, Points = pts
                        });
                        break;

                    case Line ln:
                        model.Entities.Add(new CadEntity
                        {
                            Handle = handle, Type = "line", Layer = layer,
                            Points = new List<Pt>
                            {
                                new Pt(ln.StartPoint.X, ln.StartPoint.Y),
                                new Pt(ln.EndPoint.X, ln.EndPoint.Y)
                            }
                        });
                        break;

                    case Circle c:
                        model.Entities.Add(new CadEntity
                        {
                            Handle = handle, Type = "circle", Layer = layer,
                            Position = new Pt(c.Center.X, c.Center.Y), Radius = c.Radius
                        });
                        break;

                    case DBText t:
                        // Si el texto esta centrado o alineado, su posicion real es el punto de alineacion,
                        // no el punto de insercion.
                        bool aligned = t.HorizontalMode != TextHorizontalMode.TextLeft
                                    || t.VerticalMode != TextVerticalMode.TextBase;
                        Point3d anchor = aligned ? t.AlignmentPoint : t.Position;
                        model.Entities.Add(new CadEntity
                        {
                            Handle = handle, Type = "text", Layer = layer,
                            Position = new Pt(anchor.X, anchor.Y),
                            Text = t.TextString, Height = t.Height
                        });
                        break;

                    case MText mt:
                        model.Entities.Add(new CadEntity
                        {
                            Handle = handle, Type = "text", Layer = layer,
                            Position = new Pt(mt.Location.X, mt.Location.Y),
                            Text = mt.Contents, Height = mt.TextHeight
                        });
                        break;
                }
            }

            tr.Commit();
        }

        string jsonPath = Path.ChangeExtension(db.Filename, ".json");
        JsonIo.Write(model, jsonPath);
        ed.WriteMessage($"\nEXPORTSTRUCT: {model.Entities.Count} entidades escritas en {jsonPath}\n");
    }
}
