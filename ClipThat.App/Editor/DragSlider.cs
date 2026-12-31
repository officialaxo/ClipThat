using System.Windows.Controls;
using System.Windows.Input;

namespace ClipThat.App.Editor;

/// <summary>A slider that can be pressed and dragged anywhere along its length.</summary>
public sealed class DragSlider : Slider
{
    private const double Thumb = 16;
    public event Action? Released;

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        CaptureMouse();
        Follow(e);
        e.Handled = true;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e) { if (IsMouseCaptured) Follow(e); }
    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e) { if (IsMouseCaptured) { ReleaseMouseCapture(); e.Handled = true; } }
    protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); Released?.Invoke(); }
    protected override void OnPreviewKeyUp(KeyEventArgs e) { base.OnPreviewKeyUp(e); Released?.Invoke(); }

    private void Follow(MouseEventArgs e) =>
        Value = Minimum + Math.Clamp((e.GetPosition(this).X - Thumb / 2) / Math.Max(1, ActualWidth - Thumb), 0, 1) * (Maximum - Minimum);
}
