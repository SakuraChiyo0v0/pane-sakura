// 缩放只作用于应用库内容。格子宽度不变，文件夹、拖放、字母索引和选中框跟着同一套尺寸走。
using System.Numerics;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Pane.Hosting;
using Pane.Localization;
using Pane.Settings;
using Pane.Views.Controls;
using Windows.System;

namespace Pane.Views;

public sealed partial class AppLibraryView : IPanelCtrlWheel
{
    PaneSlider? zoomSlider;
    DispatcherQueueTimer zoomSave = null!, zoomDismiss = null!;
    int wheelRemainder;
    bool zoomDirty, zoomHovered;

    void InitializeZoom()
    {
        // 在滚动内容里先处理，避免 ScrollViewer 把缩放当作上下滚动。根节点覆盖搜索行和留白。
        Contents.PointerWheelChanged += OnZoomWheel;
        CardHost.PointerWheelChanged += OnZoomWheel;
        Root.PointerWheelChanged += OnZoomWheel;
        ZoomPanel.Shadow = new ThemeShadow();
        ZoomPanel.Translation = new Vector3(0, 0, 16);
        ZoomPanel.PointerEntered += (_, _) => { zoomHovered = true; zoomDismiss.Stop(); };
        ZoomPanel.PointerExited += (_, e) =>
        {
            if (PaneHover.Inside(ZoomPanel, e)) return;
            zoomHovered = false;
            ScheduleDismiss();
        };
        zoomSave = DispatcherQueue.CreateTimer();
        zoomSave.IsRepeating = false;
        zoomSave.Interval = TimeSpan.FromMilliseconds(320);
        zoomSave.Tick += (_, _) => SaveZoom();
        zoomDismiss = DispatcherQueue.CreateTimer();
        zoomDismiss.IsRepeating = false;
        zoomDismiss.Interval = TimeSpan.FromMilliseconds(1800);
        zoomDismiss.Tick += (_, _) =>
        {
            if (!zoomHovered && zoomSlider?.IsDragging != true) HideZoom();
        };
    }

    void OnZoomWheel(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(Root).Properties;
        if (ZoomWheel(e.KeyModifiers, p.IsHorizontalMouseWheel, p.MouseWheelDelta)) e.Handled = true;
    }

    bool CanZoom => showing && drag is null && press is null && landing is null && morph is null &&
        !scrubbing && !titleEditing && menuFor is null;

    bool IPanelCtrlWheel.OnCtrlWheel(int delta) =>
        !Down(VirtualKey.Menu) && ZoomWheel(VirtualKeyModifiers.Control, false, delta);

    bool ZoomWheel(VirtualKeyModifiers modifiers, bool horizontal, int delta)
    {
        if (!CanZoom || modifiers != VirtualKeyModifiers.Control || horizontal || delta == 0) return false;
        int size = AppLibraryIconSize.Wheel(iconSize, delta, ref wheelRemainder);
        PreviewZoom(size);
        return true;
    }

    bool ZoomHasFocus()
    {
        if (ZoomPanel.Visibility != Visibility.Visible || XamlRoot is null) return false;
        var focus = FocusManager.GetFocusedElement(XamlRoot);
        return ReferenceEquals(focus, zoomSlider) || ReferenceEquals(focus, ZoomReset) ||
               ReferenceEquals(focus, ZoomOut) || ReferenceEquals(focus, ZoomIn);
    }

    bool ZoomKey(KeyRoutedEventArgs e)
    {
        if (CanZoom && e.Key is VirtualKey.Number0 or VirtualKey.NumberPad0 &&
            Down(VirtualKey.Control) && !Down(VirtualKey.Menu) && !Down(VirtualKey.Shift))
        {
            SetZoom(AppLibraryIconSize.Default);
            e.Handled = true;
            return true;
        }
        if (ZoomPanel.Visibility != Visibility.Visible) return false;
        if (e.Key == VirtualKey.Escape)
        {
            HideZoom();
            e.Handled = true;
            return true;
        }
        // 滑杆与按钮自己处理方向键和回车，不能误启动下方选中的应用。
        return ZoomHasFocus();
    }

    void OnZoomOut(object sender, RoutedEventArgs e) => SetZoom(iconSize - AppLibraryIconSize.Step);
    void OnZoomIn(object sender, RoutedEventArgs e) => SetZoom(iconSize + AppLibraryIconSize.Step);
    void OnZoomReset(object sender, RoutedEventArgs e) => SetZoom(AppLibraryIconSize.Default);

    void SetZoom(int size)
    {
        wheelRemainder = 0;
        PreviewZoom(AppLibraryIconSize.Normalize(size));
    }

    void PreviewZoom(int size)
    {
        if (!showing) return;
        if (zoomSlider is null)
        {
            zoomSlider = new PaneSlider(AppLibraryIconSize.Min, AppLibraryIconSize.Max, AppLibraryIconSize.Step,
                iconSize, FillProto.Background, FillProto.BorderBrush, HoverProto.BorderBrush, trackWidth: 248);
            AutomationProperties.SetName(zoomSlider, Strings.AppLibrary_IconSize);
            zoomSlider.ValueChanged += (_, v) => SetZoom((int)v);
            zoomSlider.Committed += (_, _) => { SaveZoom(); ScheduleDismiss(); };
            zoomSlider.DoubleTapped += (_, e) => { SetZoom(AppLibraryIconSize.Default); e.Handled = true; };
            ZoomTrack.Content = zoomSlider;
        }
        if (size != iconSize)
        {
            ApplyZoom(size);
            zoomDirty = true;
            zoomSave.Stop();
            if (!zoomSlider.IsDragging) zoomSave.Start();
        }
        ZoomPanel.Visibility = Visibility.Visible;
        RefreshZoom();
        ScheduleDismiss();
    }

    void RefreshZoom()
    {
        if (zoomSlider is not null) zoomSlider.Value = iconSize;
        ZoomNumber.Text = iconSize.ToString();
        ZoomOut.IsEnabled = iconSize > AppLibraryIconSize.Min;
        ZoomIn.IsEnabled = iconSize < AppLibraryIconSize.Max;
        ZoomReset.IsEnabled = iconSize != AppLibraryIconSize.Default;
        ZoomOut.Opacity = ZoomOut.IsEnabled ? 1 : 0.4;
        ZoomIn.Opacity = ZoomIn.IsEnabled ? 1 : 0.4;
        ZoomReset.Opacity = ZoomReset.IsEnabled ? 1 : 0.45;
    }

    void ScheduleDismiss()
    {
        zoomDismiss.Stop();
        if (ZoomPanel.Visibility == Visibility.Visible && !zoomHovered && zoomSlider?.IsDragging != true)
            zoomDismiss.Start();
    }

    void HideZoom()
    {
        zoomDismiss.Stop();
        SaveZoom();
        if (showing && ZoomHasFocus()) Input.Focus(FocusState.Programmatic);
        ZoomPanel.Visibility = Visibility.Collapsed;
        zoomHovered = false;
        wheelRemainder = 0;
    }

    void SaveZoom()
    {
        zoomSave.Stop();
        if (!zoomDirty) return;
        zoomDirty = false;
        var store = ((App)Application.Current).Store;
        if (store.TrySaveLibraryIconSize(iconSize) || !showing) return;
        ApplyZoom(store.Current.AppLibrary.IconSize);
        RefreshZoom();
        footNote = Strings.Settings_SaveFailed;
        Foot();
    }

    void ApplyZoom(int size)
    {
        // 保持顶部可见行的位置，不能因放大而跳回列表开头。
        double ratio = (size + LabelSpace) / CellHeight;
        double offset = Scroller.VerticalOffset * ratio;
        double cardOffset = CardScroller.VerticalOffset * ratio;
        iconSize = size;
        letterCells.Clear();
        Render(flip: false);
        if (offset > 0) Scroller.ChangeView(null, offset, null, true);
        if (openFolder is null) return;
        RenderCard(flip: false);
        Card.CenterPoint = new Vector3((float)Card.ActualWidth / 2, (float)Card.ActualHeight / 2, 0);
        if (cardOffset > 0) CardScroller.ChangeView(null, cardOffset, null, true);
        FrostCardSoon();
    }
}
