using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace GameLibrary.Controls;

/// <summary>
/// 让 RowDefinition.Height 这类 GridLength 属性也能做平滑动画（WPF 自带动画类型不覆盖 GridLength）。
/// 只在相同的 GridLengthUnitType 之间插值，单位不同时退化为到点切换。
/// 注意：From/To 必须是依赖属性，否则动画应用时 WPF 的 CloneCurrentValue 拷贝不到
/// 普通 CLR 属性，动画会拿到默认值（Auto）而完全不生效。
/// </summary>
public sealed class GridLengthAnimation : AnimationTimeline
{
    public static readonly DependencyProperty FromProperty = DependencyProperty.Register(
        nameof(From),
        typeof(GridLength),
        typeof(GridLengthAnimation),
        new PropertyMetadata(new GridLength(1, GridUnitType.Star)));

    public static readonly DependencyProperty ToProperty = DependencyProperty.Register(
        nameof(To),
        typeof(GridLength),
        typeof(GridLengthAnimation),
        new PropertyMetadata(new GridLength(0, GridUnitType.Star)));

    public static readonly DependencyProperty EasingFunctionProperty = DependencyProperty.Register(
        nameof(EasingFunction),
        typeof(EasingFunctionBase),
        typeof(GridLengthAnimation),
        new PropertyMetadata(null));

    public GridLength From
    {
        get => (GridLength)GetValue(FromProperty);
        set => SetValue(FromProperty, value);
    }

    public GridLength To
    {
        get => (GridLength)GetValue(ToProperty);
        set => SetValue(ToProperty, value);
    }

    public EasingFunctionBase? EasingFunction
    {
        get => (EasingFunctionBase?)GetValue(EasingFunctionProperty);
        set => SetValue(EasingFunctionProperty, value);
    }

    public override Type TargetPropertyType => typeof(GridLength);

    protected override Freezable CreateInstanceCore() => new GridLengthAnimation();

    public override object GetCurrentValue(object defaultOriginValue, object defaultDestinationValue, AnimationClock animationClock)
    {
        var progress = animationClock.CurrentProgress ?? 0d;
        if (EasingFunction != null) progress = EasingFunction.Ease(progress);

        if (From.GridUnitType == To.GridUnitType)
        {
            var value = From.Value + (To.Value - From.Value) * progress;
            return new GridLength(value, From.GridUnitType);
        }

        return progress < 1d ? From : To;
    }
}
