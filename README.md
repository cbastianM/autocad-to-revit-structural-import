# AutoCAD to Revit Structural Import

Builds a Revit structural model from a 2D AutoCAD drawing, in two steps.

1. **AutoCAD plugin** (`EXPORTSTRUCT` command): writes the model space geometry and text to JSON.
2. **Revit add-in**: reads that JSON and creates the structural elements in one transaction.

The importer identifies each floor by its grid system, creates column, beam and slab types from the drawing tags
(for example `C1 300x400`, `V1 250x500`, `LOSA e=120`) and reports whatever it cannot map.

## Drawing convention

| Layer | Content |
|---|---|
| `S-COL` | Columns |
| `S-BEAM` | Beams |
| `S-SLAB` | Slabs |
| `S-GRID`, `S-GRID-TXT` | Grid lines and labels |

Units are millimeters.

## Structure

| Project | Purpose |
|---|---|
| `StructImport.Core` | JSON contract shared by both sides |
| `StructImport.AutoCad` | AutoCAD 2027 exporter |
| `StructImport.Revit` | Revit 2026 importer |

## Build

```powershell
dotnet build .\StructImport\StructImport.slnx -c Release
```

To load the Revit add-in, set the DLL path in `StructImport.addin` and copy that file to
`%APPDATA%\Autodesk\Revit\Addins\2026\`.

`sample_structure_N1.json` is an example of the exported format.