using System.Drawing;
using System.Drawing.Printing;
using System.Windows.Forms;

namespace MuseVB.WinForms;

// ---------------------------------------------------------------------
// VB6 CommonDialog shim (MSComDlg.CommonDialog, comdlg32.ocx):
// built in, so projects referencing the OCX need no OCX file, no
// registration and no win-x86 forced architecture. One tray
// component, the full VB6 surface (ShowOpen/ShowSave/ShowColor/
// ShowFont/ShowPrinter/ShowHelp, Action, cdl* Flags), implemented
// over the WinForms common dialogs. CancelError=True raises VB6
// error 32755 (cdlCancel) when the user cancels, exactly like VB6.
// ---------------------------------------------------------------------

public class VbCommonDialog
{
    public int Index { get; set; } = -1;
    public string Name { get; set; } = "";
    public int Left { get; set; }
    public int Top { get; set; }
    public object? Tag { get; set; }
    public object? Parent { get; set; }
    public object Object => this;
    // VB6 design-time persistence noise, accepted and ignored.
    public int _ExtentX { get; set; }
    public int _ExtentY { get; set; }
    public int _Version { get; set; }

    // ---- shared -------------------------------------------------------
    public bool CancelError { get; set; }
    public int Flags { get; set; }
    public string DialogTitle { get; set; } = "";

    private int _action;
    /// <summary>VB6 Action: setting 1..6 shows Open/Save/Color/
    /// Font/Printer/Help; reading returns the last action.</summary>
    public int Action
    {
        get => _action;
        set
        {
            _action = value;
            switch (value)
            {
                case 1: ShowOpen(); break;
                case 2: ShowSave(); break;
                case 3: ShowColor(); break;
                case 4: ShowFont(); break;
                case 5: ShowPrinter(); break;
                case 6: ShowHelp(); break;
            }
        }
    }

    private void CheckCancel(DialogResult result)
    {
        if (result == DialogResult.Cancel && CancelError)
            throw new MuseVB.VBRuntimeException(32755,
                "Cancel was selected.", "MSComDlg.CommonDialog");
    }

    // ---- file dialogs ---------------------------------------------------
    public string FileName { get; set; } = "";
    /// <summary>File name without path (read-only in VB6).</summary>
    public string FileTitle =>
        FileName.Length == 0 ? "" : Path.GetFileName(FileName);
    public string Filter { get; set; } = "";
    public int FilterIndex { get; set; } = 1;
    public string DefaultExt { get; set; } = "";
    public string InitDir { get; set; } = "";
    public int MaxFileSize { get; set; }

    // cdlOFN* flag bits (subset mapped to WinForms behavior).
    private const int OfnOverwritePrompt = 0x2;
    private const int OfnHideReadOnly = 0x4;
    private const int OfnNoChangeDir = 0x8;
    private const int OfnShowHelp = 0x10;
    private const int OfnAllowMultiselect = 0x200;
    private const int OfnPathMustExist = 0x800;
    private const int OfnFileMustExist = 0x1000;
    private const int OfnCreatePrompt = 0x2000;
    private const int OfnNoReadOnlyReturn = 0x8000;

    private void ConfigureFileDialog(FileDialog dialog, bool save)
    {
        dialog.Title = DialogTitle;
        if (Filter.Length > 0) dialog.Filter = Filter;
        dialog.FilterIndex = Math.Max(1, FilterIndex);
        dialog.DefaultExt = DefaultExt.TrimStart('.');
        if (InitDir.Length > 0) dialog.InitialDirectory = InitDir;
        if (FileName.Length > 0) dialog.FileName = FileName;
        dialog.CheckPathExists = (Flags & OfnPathMustExist) != 0;
        dialog.CheckFileExists = !save &&
            (Flags & OfnFileMustExist) != 0;
        dialog.RestoreDirectory = (Flags & OfnNoChangeDir) != 0;
        dialog.ShowHelp = (Flags & OfnShowHelp) != 0;
        if (dialog is OpenFileDialog open)
        {
            open.Multiselect = (Flags & OfnAllowMultiselect) != 0;
            open.ReadOnlyChecked = (Flags & OfnNoReadOnlyReturn) == 0 &&
                (Flags & OfnHideReadOnly) == 0;
            open.ShowReadOnly = (Flags & OfnHideReadOnly) == 0;
        }
        if (dialog is SaveFileDialog saveDialog)
        {
            saveDialog.OverwritePrompt =
                (Flags & OfnOverwritePrompt) != 0;
            saveDialog.CreatePrompt = (Flags & OfnCreatePrompt) != 0;
        }
    }

    private void ReadBackFileDialog(FileDialog dialog)
    {
        FileName = dialog.FileName;
        FilterIndex = dialog.FilterIndex;
    }

    public void ShowOpen()
    {
        using var dialog = new OpenFileDialog();
        ConfigureFileDialog(dialog, save: false);
        var result = dialog.ShowDialog();
        if (result == DialogResult.OK) ReadBackFileDialog(dialog);
        CheckCancel(result);
    }

    public void ShowSave()
    {
        using var dialog = new SaveFileDialog();
        ConfigureFileDialog(dialog, save: true);
        var result = dialog.ShowDialog();
        if (result == DialogResult.OK) ReadBackFileDialog(dialog);
        CheckCancel(result);
    }

    // ---- color ----------------------------------------------------------
    /// <summary>Chosen color as an OLE integer (VB6 color format).</summary>
    public int Color { get; set; }

    public void ShowColor()
    {
        using var dialog = new ColorDialog
        {
            Color = VbConvert.FromOle(Color),
            // cdlCCFullOpen=2, cdlCCPreventFullOpen=4,
            // cdlCCShowHelp=8, cdlCCSolidColor=0x80, cdlCCAnyColor=0x100
            FullOpen = (Flags & 0x2) != 0,
            AllowFullOpen = (Flags & 0x4) == 0,
            ShowHelp = (Flags & 0x8) != 0,
            SolidColorOnly = (Flags & 0x80) != 0,
            AnyColor = (Flags & 0x100) != 0,
        };
        var result = dialog.ShowDialog();
        if (result == DialogResult.OK)
            Color = VbConvert.ToOle(dialog.Color);
        CheckCancel(result);
    }

    // ---- font -----------------------------------------------------------
    public string FontName { get; set; } = "MS Sans Serif";
    public double FontSize { get; set; } = 8;
    public bool FontBold { get; set; }
    public bool FontItalic { get; set; }
    public bool FontUnderline { get; set; }
    public bool FontStrikethru { get; set; }
    /// <summary>Font size limits (cdlCFLimitSize); 0 = no limit.
    /// Also the printer page range is FromPage/ToPage, not these.</summary>
    public int Min { get; set; }
    public int Max { get; set; }

    public void ShowFont()
    {
        var style = FontStyle.Regular;
        if (FontBold) style |= FontStyle.Bold;
        if (FontItalic) style |= FontStyle.Italic;
        if (FontUnderline) style |= FontStyle.Underline;
        if (FontStrikethru) style |= FontStyle.Strikeout;
        using var dialog = new FontDialog
        {
            // cdlCFEffects=0x100, cdlCFApply=0x200, cdlCFShowHelp=4
            ShowEffects = (Flags & 0x100) != 0,
            ShowApply = (Flags & 0x200) != 0,
            ShowHelp = (Flags & 0x4) != 0,
            ShowColor = (Flags & 0x100) != 0,
            Color = VbConvert.FromOle(Color),
            MinSize = Min,
            MaxSize = Max,
        };
        try
        {
            dialog.Font = new Font(FontName,
                (float)Math.Max(1, FontSize), style);
        }
        catch (ArgumentException)
        {
            // Unknown family: keep the dialog default font.
        }
        var result = dialog.ShowDialog();
        if (result == DialogResult.OK)
        {
            FontName = dialog.Font.Name;
            FontSize = dialog.Font.SizeInPoints;
            FontBold = dialog.Font.Bold;
            FontItalic = dialog.Font.Italic;
            FontUnderline = dialog.Font.Underline;
            FontStrikethru = dialog.Font.Strikeout;
            Color = VbConvert.ToOle(dialog.Color);
        }
        CheckCancel(result);
    }

    // ---- printer ----------------------------------------------------------
    public int Copies { get; set; } = 1;
    public int FromPage { get; set; } = 1;
    public int ToPage { get; set; } = 1;
    public bool PrinterDefault { get; set; }
    /// <summary>1 = Portrait (cdlPortrait), 2 = Landscape.</summary>
    public int Orientation { get; set; } = 1;
    /// <summary>VB6 PaperSize constants (cdlPaperLetter=1, …);
    /// mapped to the matching WinForms PaperKind when known.</summary>
    public int PaperSize { get; set; }
    /// <summary>Printer device context. WinForms printing does not
    /// hand out a raw hDC, so this stays 0 (documented limit).</summary>
    public int hDC => 0;

    private static PaperKind? PaperKindFor(int vb6PaperSize) =>
        vb6PaperSize switch
        {
            1 => PaperKind.Letter, 2 => PaperKind.LetterSmall,
            3 => PaperKind.Tabloid, 4 => PaperKind.Ledger,
            5 => PaperKind.Legal, 6 => PaperKind.Statement,
            7 => PaperKind.Executive, 8 => PaperKind.A3,
            9 => PaperKind.A4, 10 => PaperKind.A4Small,
            11 => PaperKind.A5, 12 => PaperKind.B4,
            13 => PaperKind.B5, 14 => PaperKind.Folio,
            15 => PaperKind.Quarto, 16 => PaperKind.Standard10x14,
            17 => PaperKind.Standard11x17, 18 => PaperKind.Note,
            19 => PaperKind.Number9Envelope,
            20 => PaperKind.Number10Envelope,
            21 => PaperKind.Number11Envelope,
            22 => PaperKind.Number12Envelope,
            23 => PaperKind.Number14Envelope, 24 => PaperKind.CSheet,
            25 => PaperKind.DSheet, 26 => PaperKind.ESheet,
            27 => PaperKind.DLEnvelope, 28 => PaperKind.C5Envelope,
            29 => PaperKind.C3Envelope, 30 => PaperKind.C4Envelope,
            31 => PaperKind.C6Envelope, 32 => PaperKind.C65Envelope,
            33 => PaperKind.B4Envelope, 34 => PaperKind.B5Envelope,
            35 => PaperKind.B6Envelope, 36 => PaperKind.ItalyEnvelope,
            37 => PaperKind.MonarchEnvelope,
            38 => PaperKind.PersonalEnvelope,
            39 => PaperKind.USStandardFanfold,
            40 => PaperKind.GermanStandardFanfold,
            41 => PaperKind.GermanLegalFanfold,
            _ => null,
        };

    public void ShowPrinter()
    {
        var settings = new PrinterSettings
        {
            Copies = (short)Math.Clamp(Copies, 1, 999),
            FromPage = Math.Max(1, FromPage),
            ToPage = Math.Max(1, ToPage),
            // cdlPDPageNums=2, cdlPDSelection=1
            PrintRange = (Flags & 0x2) != 0
                ? PrintRange.SomePages
                : (Flags & 0x1) != 0
                    ? PrintRange.Selection
                    : PrintRange.AllPages,
        };
        settings.DefaultPageSettings.Landscape = Orientation == 2;
        if (PaperKindFor(PaperSize) is { } kind)
            foreach (PaperSize size in settings.PaperSizes)
                if (size.Kind == kind)
                {
                    settings.DefaultPageSettings.PaperSize = size;
                    break;
                }

        // cdlPDPrintSetup=0x40 shows Page Setup instead.
        DialogResult result;
        if ((Flags & 0x40) != 0)
        {
            using var setup = new PageSetupDialog
            {
                PrinterSettings = settings,
                PageSettings = settings.DefaultPageSettings,
                ShowHelp = (Flags & 0x800) != 0,
            };
            result = setup.ShowDialog();
            if (result == DialogResult.OK)
            {
                Orientation = setup.PageSettings.Landscape ? 2 : 1;
                Copies = settings.Copies;
            }
        }
        else
        {
            using var dialog = new PrintDialog
            {
                PrinterSettings = settings,
                // cdlPDNoSelection=4, cdlPDNoPageNums=8,
                // cdlPDPrintToFile=0x20, cdlPDShowHelp=0x800
                AllowSelection = (Flags & 0x4) == 0,
                AllowSomePages = (Flags & 0x8) == 0,
                AllowPrintToFile = (Flags & 0x20) != 0,
                ShowHelp = (Flags & 0x800) != 0,
                UseEXDialog = true,
            };
            result = dialog.ShowDialog();
            if (result == DialogResult.OK)
            {
                Copies = settings.Copies;
                FromPage = settings.FromPage;
                ToPage = settings.ToPage;
                Orientation =
                    settings.DefaultPageSettings.Landscape ? 2 : 1;
            }
        }
        CheckCancel(result);
    }

    // ---- help -------------------------------------------------------------
    public string HelpFile { get; set; } = "";
    public int HelpCommand { get; set; }
    public int HelpContext { get; set; }
    public string HelpKey { get; set; } = "";

    public void ShowHelp()
    {
        if (HelpFile.Length == 0) return;
        // cdlHelpContext=1, cdlHelpIndex/Contents=3,
        // cdlHelpContextPopup=8, cdlHelpKey=0x101,
        // cdlHelpPartialKey=0x105
        var navigator = HelpCommand switch
        {
            1 or 8 => HelpNavigator.TopicId,
            3 => HelpNavigator.TableOfContents,
            0x101 or 0x105 => HelpNavigator.KeywordIndex,
            _ => HelpNavigator.TableOfContents,
        };
        object? param = navigator switch
        {
            HelpNavigator.TopicId => HelpContext,
            HelpNavigator.KeywordIndex => HelpKey,
            _ => null,
        };
        Help.ShowHelp(null, HelpFile, navigator, param);
    }

    public void AboutBox() =>
        MessageBox.Show("Microsoft Common Dialog Control (MuseVB shim)",
            "About", MessageBoxButtons.OK, MessageBoxIcon.Information);
}
