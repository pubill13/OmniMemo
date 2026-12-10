using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace Memoit.Views;

internal sealed class KoreanImeComposition : VisualLineElementGenerator
{
    private const int WmInputLangChange = 0x0051;
    private const int WmImeStartComposition = 0x010D;
    private const int WmImeEndComposition = 0x010E;
    private const int WmImeComposition = 0x010F;
    private const int GcsCompStr = 0x0008;
    private const int GcsResultStr = 0x0800;
    private const int KoreanLanguageId = 0x0412;

    private readonly TextArea textArea;
    private string preview = "";
    private int previewOffset;

    internal KoreanImeComposition(Window window, TextArea textArea)
    {
        this.textArea = textArea;
        textArea.TextView.ElementGenerators.Add(this);
        window.SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(window)).AddHook(OnWindowMessage);
        textArea.LostKeyboardFocus += (_, _) => UpdatePreview("");
        textArea.DocumentChanged += (_, _) => UpdatePreview("");
        textArea.Caret.PositionChanged += (_, _) =>
        {
            if (preview.Length != 0) UpdatePreview(preview);
        };
    }

    private nint OnWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        switch (message)
        {
            case WmImeStartComposition when textArea.IsKeyboardFocused && IsKoreanInput():
                // AvalonEdit normally lets Windows open a composition window over the document.
                handled = true;
                break;
            case WmImeComposition when textArea.IsKeyboardFocused && IsKoreanInput():
                long flags = lParam.ToInt64();
                if ((flags & GcsCompStr) != 0)
                {
                    UpdatePreview(ReadComposition(hwnd));
                    // Forward any committed text through the normal Windows input path.
                    handled = true;
                    if ((flags & GcsResultStr) != 0)
                        return DefWindowProc(hwnd, message, wParam, GcsResultStr);
                }
                else if (flags == 0 || (flags & GcsResultStr) != 0) UpdatePreview("");
                break;
            case WmImeEndComposition:
            case WmInputLangChange:
                UpdatePreview("");
                break;
        }
        return 0;
    }

    private void UpdatePreview(string text)
    {
        int offset = text.Length == 0 ? 0 : textArea.Caret.Offset;
        if (text == preview && offset == previewOffset) return;

        int oldOffset = previewOffset;
        bool hadPreview = preview.Length != 0;
        preview = text;
        previewOffset = offset;
        if (hadPreview) textArea.TextView.Redraw(oldOffset, 0);
        if (text.Length != 0 && (!hadPreview || offset != oldOffset)) textArea.TextView.Redraw(offset, 0);
    }

    public override int GetFirstInterestedOffset(int startOffset) =>
        preview.Length != 0 && startOffset <= previewOffset ? previewOffset : -1;

    public override VisualLineElement ConstructElement(int offset)
    {
        var properties = CurrentContext.GlobalTextRunProperties;
        var typeface = properties.Typeface;
        var composition = new TextBlock
        {
            Text = preview,
            FontFamily = typeface.FontFamily,
            FontSize = properties.FontRenderingEmSize,
            FontStyle = typeface.Style,
            FontWeight = typeface.Weight,
            FontStretch = typeface.Stretch,
            Foreground = properties.ForegroundBrush,
            TextDecorations = TextDecorations.Underline,
            IsHitTestVisible = false
        };
        TextBlock.SetBaselineOffset(composition, textArea.TextView.DefaultBaseline);
        // A zero-length element makes room in the layout without editing the document.
        return new InlineObjectElement(0, composition);
    }

    private static bool IsKoreanInput() => (GetKeyboardLayout(0).ToInt64() & 0xffff) == KoreanLanguageId;

    private static string ReadComposition(nint hwnd)
    {
        nint context = ImmGetContext(hwnd);
        if (context == 0) return "";
        try
        {
            int size = ImmGetCompositionString(context, GcsCompStr, null, 0);
            if (size <= 0) return "";
            var bytes = new byte[size];
            int read = ImmGetCompositionString(context, GcsCompStr, bytes, bytes.Length);
            return read > 0 ? Encoding.Unicode.GetString(bytes, 0, read) : "";
        }
        finally { ImmReleaseContext(hwnd, context); }
    }

    [DllImport("user32.dll")]
    private static extern nint GetKeyboardLayout(uint threadId);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern nint DefWindowProc(nint hwnd, int message, nint wParam, nint lParam);

    [DllImport("imm32.dll")]
    private static extern nint ImmGetContext(nint hwnd);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmReleaseContext(nint hwnd, nint context);

    [DllImport("imm32.dll", EntryPoint = "ImmGetCompositionStringW")]
    private static extern int ImmGetCompositionString(nint context, int index, [Out] byte[]? buffer, int bufferLength);
}
