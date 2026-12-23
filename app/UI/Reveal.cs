using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace FreeFall.UI;

/// <summary>Slides its content open and shut, and glides to the new height when the content changes size.</summary>
public sealed class Reveal : Decorator
{
    public static readonly DependencyProperty ShownProperty = DependencyProperty.Register(nameof(Shown), typeof(double), typeof(Reveal), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
    /// <summary>How much of the content is showing, in units of height. Animated.</summary>
    public double Shown { get => (double)GetValue(ShownProperty); set => SetValue(ShownProperty, value); }

    public int Milliseconds { get; set; } = 160;
    double _target;
    bool _open;

    public Reveal() { ClipToBounds = true; Opacity = 0; IsHitTestVisible = false; }

    public bool IsOpen { get => _open; set { if (_open == value) return; _open = value; IsHitTestVisible = value; InvalidateMeasure(); } }

    /// <summary>The height it is heading for.</summary>
    public double Target => _target;

    protected override Size MeasureOverride(Size room)
    {
        if (Child is null) return default;
        Child.Measure(new(room.Width, double.PositiveInfinity));
        var target = _open ? Child.DesiredSize.Height : 0;
        if (Math.Abs(target - _target) > 0.5)
        {
            _target = target;
            // Not during layout.
            Dispatcher.BeginInvoke(() =>
            {
                var time = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? Milliseconds : 1);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                BeginAnimation(ShownProperty, new DoubleAnimation(_target, time) { EasingFunction = ease });
                BeginAnimation(OpacityProperty, new DoubleAnimation(_target > 0 ? 1 : 0, time) { EasingFunction = ease });
            });
        }
        return new(Child.DesiredSize.Width, Shown);
    }

    protected override Size ArrangeOverride(Size room)
    {
        Child?.Arrange(new(0, 0, room.Width, Child.DesiredSize.Height));
        return room;
    }
}
