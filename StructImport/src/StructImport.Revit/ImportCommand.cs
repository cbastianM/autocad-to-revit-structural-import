using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using StructImport.Core;

namespace StructImport.RevitAddin;

/// <summary>
/// Comando "Importar estructura": pide el JSON exportado desde AutoCAD y crea
/// los elementos en el modelo activo dentro de una sola transaccion.
/// </summary>
[Transaction(TransactionMode.Manual)]
public class ImportCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        Document doc = commandData.Application.ActiveUIDocument.Document;

        using var dlg = new OpenFileDialog
        {
            Title = "Selecciona el JSON exportado desde AutoCAD (EXPORTSTRUCT)",
            Filter = "JSON estructural (*.json)|*.json"
        };
        if (dlg.ShowDialog() != DialogResult.OK) return Result.Cancelled;

        CadModel model;
        try
        {
            model = JsonIo.Read(dlg.FileName);
        }
        catch (Exception ex)
        {
            message = "No se pudo leer el JSON: " + ex.Message;
            return Result.Failed;
        }

        using var tx = new Transaction(doc, "Importar estructura desde DWG");
        tx.Start();
        MappingReport report;
        try
        {
            report = new StructMapper(doc).Build(model);
            tx.Commit();
        }
        catch (Exception ex)
        {
            tx.RollBack();
            message = ex.Message;
            return Result.Failed;
        }

        Autodesk.Revit.UI.TaskDialog.Show("Importar estructura", report.ToText());
        return Result.Succeeded;
    }
}
