using Dalamud.Interface.ImGuiNotification;
using Glamourer.Designs;
using Glamourer.Interop.EorzeaCollection;
using ImSharp;
using Luna;

namespace Glamourer.Gui.Tabs.DesignTab;

public sealed class ImportDesignButton(DesignConverter converter, DesignManager manager, EorzeaCollectionImporter eorzeaCollection)
    : BaseIconButton<AwesomeIcon>
{
    private string _clipboardText = string.Empty;
    private string _defaultName   = string.Empty;

    private Task<EorzeaCollectionImporter.Result>? _webImport;
    private string                                 _webImportName = string.Empty;

    public override AwesomeIcon Icon
        => LunaStyle.ImportIcon;

    public override bool HasTooltip
        => true;

    public override bool Enabled
        => _webImport is null;

    public override void DrawTooltip()
        => Im.Text(_webImport is null
            ? "Try to import a design from your clipboard.\nThis also supports links to glamours on Eorzea Collection."u8
            : "Importing a glamour from Eorzea Collection..."u8);

    public override void OnClick()
    {
        try
        {
            _clipboardText = Im.Clipboard.GetUtf16();
            EorzeaCollectionPage.TryParseUrl(_clipboardText, out _, out _defaultName);
            Im.Popup.Open("##ImportDesign"u8);
        }
        catch (Exception)
        {
            Glamourer.Messager.NotificationMessage("Could not import data from clipboard.", NotificationType.Error, false);
        }
    }

    protected override void PostDraw()
    {
        FinishWebImport();
        if (!InputPopup.OpenName("##ImportDesign"u8, _defaultName, out var newName))
            return;

        if (_clipboardText.Length is 0)
            return;

        if (StartWebImport(newName))
        {
            _clipboardText = string.Empty;
            return;
        }

        var design = converter.FromBase64(_clipboardText, true, true, out _);
        if (design is Design d)
            manager.CreateClone(d, newName, true);
        else if (design is not null)
            manager.CreateClone(design, newName, true);
        else
            Glamourer.Messager.NotificationMessage("Could not create a design, clipboard did not contain valid design data.",
                NotificationType.Error, false);
        _clipboardText = string.Empty;
    }

    /// <summary> Start importing from Eorzea Collection in the background if the clipboard contains a link to a glamour or a copied page. </summary>
    private bool StartWebImport(string name)
    {
        if (EorzeaCollectionPage.TryParseUrl(_clipboardText, out var url, out _))
            _webImport = eorzeaCollection.ImportUrl(url);
        else if (EorzeaCollectionPage.IsPageText(_clipboardText))
            _webImport = eorzeaCollection.ImportPage(_clipboardText);
        else
            return false;

        _webImportName = name;
        return true;
    }

    /// <summary> Create the design on the main thread as soon as the background import is finished. </summary>
    private void FinishWebImport()
    {
        if (_webImport is not { IsCompleted: true } import)
            return;

        _webImport = null;
        try
        {
            var result = import.GetAwaiter().GetResult();
            manager.CreateClone(eorzeaCollection.CreateDesign(result), _webImportName, true);
            Glamourer.Messager.NotificationMessage($"Imported {result.Count} items from Eorzea Collection.", NotificationType.Success, false);
        }
        catch (EorzeaCollectionException ex)
        {
            Glamourer.Messager.NotificationMessage(ex.Message, NotificationType.Error, false);
        }
        catch (Exception ex)
        {
            Glamourer.Messager.NotificationMessage(ex, "Could not import the glamour from Eorzea Collection.", NotificationType.Error, false);
        }
    }
}
