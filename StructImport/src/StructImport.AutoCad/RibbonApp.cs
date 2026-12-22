using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Windows;

[assembly: ExtensionApplication(typeof(StructImport.AutoCadPlugin.RibbonApp))]

namespace StructImport.AutoCadPlugin;

/// <summary>
/// Crea la pestaña "StructImport" en la cinta de AutoCAD con un botón que ejecuta EXPORTSTRUCT.
/// AutoCAD llama a Initialize al cargar el plugin (con el paquete, al iniciar).
/// </summary>
public class RibbonApp : IExtensionApplication
{
    private const string TabId = "STRUCTIMPORT_TAB";

    public void Initialize()
    {
        if (ComponentManager.Ribbon != null)
        {
            AddRibbon();
        }
        else
        {
            // La cinta aun no esta lista: esperar a que se inicialice.
            ComponentManager.ItemInitialized += OnItemInitialized;
        }
    }

    public void Terminate()
    {
    }

    private void OnItemInitialized(object sender, RibbonItemEventArgs e)
    {
        if (ComponentManager.Ribbon == null) return;
        ComponentManager.ItemInitialized -= OnItemInitialized;
        AddRibbon();
    }

    private static void AddRibbon()
    {
        RibbonControl ribbon = ComponentManager.Ribbon;
        if (ribbon.FindTab(TabId) != null) return; // ya agregada

        var tab = new RibbonTab { Title = "StructImport", Id = TabId };
        ribbon.Tabs.Add(tab);

        var source = new RibbonPanelSource { Title = "Estructura" };
        var button = new RibbonButton
        {
            Text = "Exportar JSON",
            ShowText = true,
            Orientation = Orientation.Vertical,
            Size = RibbonItemSize.Large,
            LargeImage = LoadIcon("icon32.png"),
            Image = LoadIcon("icon16.png"),
            ToolTip = "Exporta el dibujo activo a un JSON para Revit (EXPORTSTRUCT)",
            CommandHandler = new SendCommand("EXPORTSTRUCT")
        };
        source.Items.Add(button);

        tab.Panels.Add(new RibbonPanel { Source = source });
    }

    /// <summary>Carga un icono embebido en el DLL (carpeta Resources).</summary>
    private static BitmapImage LoadIcon(string fileName)
    {
        using Stream stream = typeof(RibbonApp).Assembly
            .GetManifestResourceStream("StructImport.AutoCadPlugin.Resources." + fileName);
        if (stream == null) return null;

        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>Envia un comando de AutoCAD al documento activo.</summary>
    private sealed class SendCommand : ICommand
    {
        private readonly string command;

        public SendCommand(string command)
        {
            this.command = command;
        }

        public bool CanExecute(object parameter) => true;

        public event EventHandler CanExecuteChanged
        {
            add { }
            remove { }
        }

        public void Execute(object parameter)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            doc?.SendStringToExecute(command + "\n", true, false, false);
        }
    }
}
