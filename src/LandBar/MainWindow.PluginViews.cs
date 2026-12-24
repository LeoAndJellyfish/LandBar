using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using LandBar.Core;
using LandBar.Plugins;
using LandBar.Presentation;

namespace LandBar;

public partial class MainWindow
{
    private string? _activePluginTabKey;
    private string _pluginChoicesKey = "";
    private bool _forceBuiltinPluginManagement;
    private readonly Dictionary<string, string> _pluginContextKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (PluginView Left, PluginView Right, string LeftTitle, string RightTitle, PluginView Merged)> _mergedRingCache = new(StringComparer.Ordinal);
    private readonly PluginViewPresenter _measureLeft = new(), _measureRight = new(), _measureCenter = new();
    private CompactWidgetLayout _compactLayout = CompactWidgetLayout.Calculate(680, 112, 0, 0);
    private IReadOnlyList<PluginView> CurrentPluginViews => _exampleMode || !_settings.EnablePluginViews
        ? Array.Empty<PluginView>() : _plugins?.Views ?? Array.Empty<PluginView>();
    private sealed record PluginTab(string Key, string Title, string PluginId, PluginView? View);
    private IReadOnlyList<PluginTab> PluginTabs => CurrentPluginViews.Where(view => view.Slot == "activity.tab")
        .Select(view => new PluginTab(view.StableKey, view.Title ?? view.Id, view.PluginId, view))
        .Concat(CurrentPluginCards.GroupBy(card => card.PluginId).Select(group => new PluginTab("cards:" + group.Key,
            _plugins?.Plugins.FirstOrDefault(plugin => plugin.Id == group.Key)?.Name ?? group.Key, group.Key, null)))
        .ToArray();
    private PluginTab? ActivePluginTab => PluginTabs.FirstOrDefault(tab => tab.Key == _activePluginTabKey);
    private IReadOnlyList<PluginCard> ActivePluginCards => CurrentPluginCards
        .Where(card => ActivePluginTab?.PluginId == card.PluginId).ToArray();

    private PluginView? SelectedPluginView(string slot)
    {
        return BoundPluginView(slot, CurrentPluginViews);
    }

    private static bool IsMergeableRingWidget(PluginView view) =>
        PluginViewPlacement.IsSideWidget(view) && view.Root.Type == "ring";

    private static bool CanMergeSideRings(PluginView first, PluginView second, string side) =>
        first.StableKey != second.StableKey && first.PluginId != second.PluginId &&
        IsMergeableRingWidget(first) && IsMergeableRingWidget(second) &&
        PluginViewPlacement.SupportsSide(first, side) && PluginViewPlacement.SupportsSide(second, side);

    private static (PluginView Left, PluginView Right) OrderMergedRings(PluginView first, PluginView second) =>
        first.PluginId == "gemini-balance" && second.PluginId == "codex-balance" ? (second, first) : (first, second);

    private IReadOnlyList<string> PersistedSlotKeys(string slot)
    {
        if (_settings.PluginViewBindings?.TryGetValue(slot, out var raw) != true || string.IsNullOrWhiteSpace(raw))
            return Array.Empty<string>();
        int limit = slot is "idle.left" or "idle.right" ? 2 : 1;
        return raw.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).Take(limit).ToArray();
    }

    private void SetPersistedSlotKeys(string slot, IReadOnlyList<string> keys)
    {
        _settings.PluginViewBindings ??= new(StringComparer.Ordinal);
        if (keys.Count == 0) _settings.PluginViewBindings.Remove(slot);
        else _settings.PluginViewBindings[slot] = string.Join("|", keys);
    }

    private IReadOnlyList<PluginView> BoundPluginViews(string slot, IReadOnlyList<PluginView> views)
    {
        var keys = PersistedSlotKeys(slot);
        if (keys.Count == 0) return Array.Empty<PluginView>();
        if (slot is not ("idle.left" or "idle.right"))
        {
            var single = views.FirstOrDefault(view => view.StableKey == keys[0] && PluginViewPlacement.CanUseSlot(view, slot));
            return single is null ? Array.Empty<PluginView>() : new[] { single };
        }
        string side = slot[5..];
        string other = slot == "idle.left" ? "idle.right" : "idle.left";
        var otherKeys = PersistedSlotKeys(other);
        var resolved = new List<PluginView>(2);
        foreach (string key in keys)
        {
            var view = views.FirstOrDefault(item => item.StableKey == key && PluginViewPlacement.CanUseSlot(item, slot));
            if (view is null) continue;
            // Recover duplicate persisted bindings without rendering the same widget twice.
            if (otherKeys.Contains(key, StringComparer.Ordinal) && PluginViewPlacement.CanUseSlot(view, other) &&
                PluginViewPlacement.DefaultSide(view) != side) continue;
            resolved.Add(view);
        }
        if (resolved.Count == 2)
        {
            if (CanMergeSideRings(resolved[0], resolved[1], side))
            {
                var ordered = OrderMergedRings(resolved[0], resolved[1]);
                return new[] { ordered.Left, ordered.Right };
            }
            return new[] { resolved[0] };
        }
        return resolved;
    }

    private PluginView? BoundPluginView(string slot, IReadOnlyList<PluginView> views)
    {
        var bound = BoundPluginViews(slot, views);
        return bound.Count switch
        {
            0 => null,
            1 => bound[0],
            _ => ComposeMergedRingView(slot, bound[0], bound[1], views)
        };
    }

    private string WidgetDisplayTitle(PluginView view, IReadOnlyList<PluginView> views)
    {
        string name = _plugins?.Plugins.FirstOrDefault(plugin => plugin.Id == view.PluginId)?.Name ?? view.PluginId;
        return view.Title ?? (views.Count(other => other.PluginId == view.PluginId && PluginViewPlacement.IsSideWidget(other)) > 1
            ? name + " · " + view.Id : name);
    }

    private static string CompactDualRingText(string raw)
    {
        string value = raw.Trim();
        if (value.Length == 0) return "—";
        if (value.Length > 1 && value.EndsWith('%')) value = value[..^1].Trim();
        if (value.Length == 0) return "—";
        return value.Length <= 3 ? value : value[..3];
    }

    private static string QuotaTooltipValue(string raw)
    {
        string value = raw.Trim();
        if (value.Length == 0 || value == "—") return "—";
        return value.EndsWith('%') ? value : value + "%";
    }

    private PluginView ComposeMergedRingView(string slot, PluginView leftView, PluginView rightView, IReadOnlyList<PluginView> allViews)
    {
        string leftTitle = WidgetDisplayTitle(leftView, allViews);
        string rightTitle = WidgetDisplayTitle(rightView, allViews);
        string cacheKey = $"{slot}:{leftView.StableKey}|{rightView.StableKey}";
        if (_mergedRingCache.TryGetValue(cacheKey, out var cached) &&
            ReferenceEquals(cached.Left, leftView) && ReferenceEquals(cached.Right, rightView) &&
            cached.LeftTitle == leftTitle && cached.RightTitle == rightTitle)
            return cached.Merged;
        string leftColor = leftView.Root.Color ?? "#BEDDC9";
        string rightColor = rightView.Root.Color ?? "#B7C8FF";
        string tooltip = $"{leftTitle} {QuotaTooltipValue(leftView.Root.Text)} · {rightTitle} {QuotaTooltipValue(rightView.Root.Text)}";
        var spec = new DualRingSpec(
            leftView.PluginId, leftTitle, leftView.Root.Value ?? 0, CompactDualRingText(leftView.Root.Text), leftColor, leftView.Root.TrackColor,
            rightView.PluginId, rightTitle, rightView.Root.Value ?? 0, CompactDualRingText(rightView.Root.Text), rightColor, rightView.Root.TrackColor,
            tooltip);
        var updatedAt = leftView.UpdatedAt >= rightView.UpdatedAt ? leftView.UpdatedAt : rightView.UpdatedAt;
        var merged = new PluginView(
            leftView.PluginId, $"merged:{leftView.StableKey}|{rightView.StableKey}", slot,
            new PluginNode { Type = "ring", Width = 30, Height = 30, Thickness = 2.6, DualRing = spec },
            updatedAt, $"{leftTitle} + {rightTitle}",
            AllowStandalone: leftView.AllowStandalone && rightView.AllowStandalone);
        if (_mergedRingCache.Count >= 16) _mergedRingCache.Clear();
        _mergedRingCache[cacheKey] = (leftView, rightView, leftTitle, rightTitle, merged);
        return merged;
    }

    private PluginView? PagePluginView()
    {
        if (_view == IslandView.Activity)
            return _pluginsTab ? ActivePluginTab?.View ?? SelectedPluginView("plugins.page")
                : SelectedPluginView(_notificationsTab ? "notifications.page" : "media.page");
        return _view switch
        {
            IslandView.ControlCenter => SelectedPluginView("controlCenter.page"),
            IslandView.Settings => SelectedPluginView("settings.page"),
            IslandView.PluginSettings when !_forceBuiltinPluginManagement => SelectedPluginView("pluginManagement.page"),
            _ => null
        };
    }

    private void RenderPluginTabs()
    {
        var activeContexts = CurrentPluginViews.Select(view => view.PluginId + ":" + view.Slot).ToHashSet(StringComparer.Ordinal);
        foreach (string contextKey in _pluginContextKeys.Keys.Where(key => !activeContexts.Contains(key)).ToArray()) _pluginContextKeys.Remove(contextKey);
        var tabs = PluginTabs;
        SyncActivityTabChoices(tabs);
    }

    private void PluginTab_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string key) return;
        SelectActivityTab(key); e.Handled = true;
    }

    private CompactWidgetLayout CalculateCompactPluginLayout(double builtinWidth, double availableWidth, int mediaCount)
    {
        var content = SelectedPluginView("idle.content");
        var left = SelectedPluginView("idle.left"); var right = SelectedPluginView("idle.right");
        return CompactWidgetLayout.Calculate(Math.Max(80, availableWidth), builtinWidth,
            MeasureCompactView(_measureLeft, left, 64), MeasureCompactView(_measureRight, right, 64),
            content is null ? null : MeasureCompactView(_measureCenter, content, 400), mediaCount);
    }

    private double MeasureCompactView(PluginViewPresenter presenter, PluginView? view, double maximumWidth)
    {
        presenter.SetValue(TextElement.FontFamilyProperty, FontFamily);
        VisualTreeHelper.SetRootDpi(presenter, VisualTreeHelper.GetDpi(this));
        presenter.Present(view, maximumWidth, 36);
        if (view is null) return 0;
        presenter.Measure(new Size(maximumWidth, 36));
        return Math.Clamp(Math.Ceiling(presenter.DesiredSize.Width), 1, maximumWidth);
    }

    private void PresentPluginViews(bool compact, bool activity, PluginView? page, double width, double height)
    {
        bool standalone = compact && _standaloneComponent is not null;
        double margin = standalone ? (_compactLayout.Width - _compactLayout.CenterWidth) / 2 - 1 : 12;
        CompactView.Margin = new Thickness(margin, 0, margin, 0);
        CompactLeftColumn.Width = new GridLength(compact ? _compactLayout.LeftWidth : 0);
        CompactRightColumn.Width = new GridLength(compact ? _compactLayout.RightWidth : 0);
        PresentSlot(PluginIdleLeft, compact && _compactLayout.ShowLeft ? SelectedPluginView("idle.left") : null, 64, 36);
        PresentSlot(PluginIdleRight, compact && _compactLayout.ShowRight ? SelectedPluginView("idle.right") : null, 64, 36);
        var idleContent = compact && !standalone ? SelectedPluginView("idle.content") : null;
        PresentSlot(PluginIdleContent, idleContent, Math.Max(1, _compactLayout.CenterWidth), 36);
        PresentSlot(PluginStandalone, standalone ? _standaloneComponent?.View : null, Math.Max(1, _compactLayout.CenterWidth), 36);
        SetVisible(BuiltinCompactView, idleContent is null && (!standalone || _standaloneComponent?.View is null));
        bool customActivity = activity && _view == IslandView.Activity && page is not null;
        SetVisible(ActivityOverrideScroll, customActivity);
        if (customActivity)
        {
            SetVisible(EventItems, false); SetVisible(EmptyState, false); SetVisible(PageControls, false);
            SetVisible(ClearNotificationsButton, false);
        }
        else SetVisible(EventItems, activity);
        PresentSlot(ActivityOverrideContent, customActivity ? page : null, Math.Max(1, width - 44), Math.Max(1, height - 62));
        bool customPage = !activity && !compact && page is not null;
        SetVisible(PageOverrideView, customPage);
        if (customPage)
        {
            SetVisible(ControlCenterView, false); SetVisible(SettingsScroll, false); SetVisible(PluginManagementScroll, false);
            OverridePageTitle.Text = page?.Title ?? SlotTitle(page!.Slot);
        }
        PresentSlot(PageOverrideContent, customPage ? page : null, Math.Max(1, width - 32), Math.Max(1, height - 68));
        if (_view != IslandView.PluginSettings) _forceBuiltinPluginManagement = false;
        SendPluginContexts(page);
    }

    private void PresentSlot(PluginViewPresenter presenter, PluginView? view, double width, double height)
    {
        presenter.Present(view, width, height);
        SetVisible(presenter, view is not null);
        presenter.Tag = view?.StableKey;
    }

    private bool TryOpenDualRingHalf(DualRingSpec dual, double localX, double width)
    {
        bool rightHalf = width > 0 && localX >= width / 2.0;
        string primary = rightHalf ? dual.RightPluginId : dual.LeftPluginId;
        string fallback = rightHalf ? dual.LeftPluginId : dual.RightPluginId;
        return TryOpenPluginActivity(primary) || TryOpenPluginActivity(fallback);
    }

    private bool TryOpenDualRingHalf(DualRingSpec dual, FrameworkElement element, System.Windows.Input.MouseEventArgs e) =>
        TryOpenDualRingHalf(dual, e.GetPosition(element).X, element.ActualWidth);

    private bool TryInvokeDirectWidgetAction(PluginView? view)
    {
        if (view is not { Root.DualRing: null, Root.ActionId: { } action } || _plugins is null) return false;
        RecordInteraction();
        _ = _plugins.ViewActionAsync(view.PluginId, view.Id, action);
        return true;
    }

    private void PluginIdle_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is PluginViewPresenter { View.Root.DualRing: { } dual } presenter)
        {
            if (!TryOpenDualRingHalf(dual, presenter, e)) OpenActivity();
            e.Handled = true;
            return;
        }
        if (sender is PluginViewPresenter { View: { } directView } && TryInvokeDirectWidgetAction(directView))
        {
            e.Handled = true;
            return;
        }
        if ((sender as FrameworkElement)?.Tag is not string key) return;
        var widget = CurrentPluginViews.FirstOrDefault(view => view.StableKey == key);
        if (!TryOpenPluginActivity(widget?.PluginId)) OpenActivity();
        e.Handled = true;
    }

    private bool TryOpenPluginActivity(string? pluginId)
    {
        var tab = PluginTabs.FirstOrDefault(tab => tab.PluginId == pluginId);
        if (tab is null) return false;
        _activePluginTabKey = tab.Key; _pluginsTab = true; _notificationsTab = false;
        ChangeView(IslandView.Activity);
        return true;
    }

    private void ConfigureViewPresenters()
    {
        foreach (var presenter in new[] { PluginIdleLeft, PluginIdleRight, PluginIdleContent, PluginStandalone, ActivityOverrideContent, PageOverrideContent })
            presenter.ActionRequested += async action =>
            {
                if (presenter.View is not { } view || _plugins is null) return;
                RecordInteraction();
                await _plugins.ViewActionAsync(view.PluginId, view.Id, action);
            };
    }

    private static string SlotTitle(string slot) => slot switch
    {
        "idle.widget" or "idle.left" or "idle.right" => "收起态组件", "idle.content" => "收起态 · 主体",
        "media.page" => "媒体页面", "notifications.page" => "通知页面", "plugins.page" => "卡片页面",
        "activity.tab" => "独立标签页", "controlCenter.page" => "控制中心", "settings.page" => "设置页面",
        "pluginManagement.page" => "插件管理", _ => slot
    };

    private void RenderPluginViewChoices()
    {
        var views = _plugins?.Views ?? Array.Empty<PluginView>();
        SetVisible(PluginViewsSection, views.Count > 0);
        PluginViewsToggle.Content = _settings.EnablePluginViews ? "停用插件界面" : "启用插件界面";
        string key = _settings.EnablePluginViews + ":" + string.Join("|", views.Select(view => view.StableKey + ":" + view.Slot + ":" + view.Root.Type + ":" + view.Title +
            ":" + view.Placement?.DefaultSide + ":" + string.Join(",", view.Placement?.AllowedSides ?? []))) +
            ":" + string.Join("|", (_settings.PluginViewBindings ?? []).OrderBy(pair => pair.Key).Select(pair => pair.Key + pair.Value));
        if (key == _pluginChoicesKey) return;
        _pluginChoicesKey = key;
        var leftBound = BoundPluginViews("idle.left", views);
        var rightBound = BoundPluginViews("idle.right", views);
        PluginViewChoices.ItemsSource = views.Where(view => view.Slot != "activity.tab").Select(view =>
        {
            bool widget = PluginViewPlacement.IsSideWidget(view);
            bool left = leftBound.Any(item => item.StableKey == view.StableKey);
            bool right = rightBound.Any(item => item.StableKey == view.StableKey);
            bool merged = (left && leftBound.Count > 1) || (right && rightBound.Count > 1);
            string name = _plugins?.Plugins.FirstOrDefault(plugin => plugin.Id == view.PluginId)?.Name ?? view.PluginId;
            string hint = view.Placement?.AllowedSides.Count == 1
                ? "固定" + (view.Placement.DefaultSide == "left" ? "左侧" : "右侧") : "左右可选";
            string source = widget ? (view.Title is null ? "收起态组件" : name) + " · " + hint : name;
            if (widget && merged && _settings.EnablePluginViews) source += " · 已合并同侧圆环";
            return new
            {
                Key = view.StableKey, Title = widget ? WidgetDisplayTitle(view, views) : view.Title ?? SlotTitle(view.Slot),
                Source = source,
                PositionHint = widget ? hint : "",
                LeftVisibility = PluginViewPlacement.SupportsSide(view, "left") ? Visibility.Visible : Visibility.Collapsed,
                RightVisibility = PluginViewPlacement.SupportsSide(view, "right") ? Visibility.Visible : Visibility.Collapsed,
                LeftTag = view.StableKey + "|left", RightTag = view.StableKey + "|right",
                LeftBackground = Brush(left && _settings.EnablePluginViews ? "#31463B" : "#24242B"),
                RightBackground = Brush(right && _settings.EnablePluginViews ? "#31463B" : "#24242B"),
                LeftForeground = Brush(left && _settings.EnablePluginViews ? "#D4EFDE" : "#CCCCD6"),
                RightForeground = Brush(right && _settings.EnablePluginViews ? "#D4EFDE" : "#CCCCD6"),
                UseVisibility = widget ? Visibility.Collapsed : Visibility.Visible,
                ToggleText = BoundPluginView(view.Slot, views)?.StableKey == view.StableKey ? "还原" : "使用"
            };
        }).ToArray();
    }

    /// <summary>Moves one widget atomically, merging two distinct plugins' rings on the same side or swapping compatible occupants.</summary>
    private bool TryAssignPluginSide(string key, string side)
    {
        var views = _plugins?.Views ?? Array.Empty<PluginView>();
        var view = views.FirstOrDefault(view => view.StableKey == key);
        if (view is null || !PluginViewPlacement.SupportsSide(view, side)) return false;
        string target = "idle." + side, other = side == "left" ? "idle.right" : "idle.left";
        string otherSide = side == "left" ? "right" : "left";
        bool moving = BoundPluginViews(other, views).Any(item => item.StableKey == key);
        var targetOccupants = BoundPluginViews(target, views).Where(item => item.StableKey != key).ToList();
        var remainingOther = PersistedSlotKeys(other).Where(item => item != key).ToList();
        SetPersistedSlotKeys(other, remainingOther);
        if (targetOccupants.Count >= 1 && IsMergeableRingWidget(view) &&
            targetOccupants.All(occupant => CanMergeSideRings(occupant, view, side)))
        {
            var ordered = OrderMergedRings(targetOccupants[^1], view);
            SetPersistedSlotKeys(target, new[] { ordered.Left.StableKey, ordered.Right.StableKey });
        }
        else
        {
            if (moving && targetOccupants.Count > 0 && remainingOther.Count == 0)
            {
                var movable = targetOccupants.Where(occupant => PluginViewPlacement.SupportsSide(occupant, otherSide))
                    .Select(occupant => occupant.StableKey).ToList();
                if (movable.Count > 0) SetPersistedSlotKeys(other, movable);
            }
            SetPersistedSlotKeys(target, new[] { key });
        }
        return true;
    }

    private bool TogglePluginSide(string key, string side)
    {
        string slot = "idle." + side;
        if (_settings.EnablePluginViews && BoundPluginViews(slot, _plugins?.Views ?? Array.Empty<PluginView>()).Any(item => item.StableKey == key))
        {
            // Clicking the highlighted side withdraws only this widget, preserving a co-bound companion ring.
            foreach (string entry in new[] { "idle.left", "idle.right" })
                SetPersistedSlotKeys(entry, PersistedSlotKeys(entry).Where(item => item != key).ToList());
            return true;
        }
        return TryAssignPluginSide(key, side);
    }

    private void SelectPluginSide_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_demo || (sender as FrameworkElement)?.Tag is not string tag) return;
        int separator = tag.LastIndexOf('|');
        if (separator < 0) return;
        string key = tag[..separator], side = tag[(separator + 1)..];
        if (!TogglePluginSide(key, side)) return;
        _settings.EnablePluginViews = true;
        _settings.Save(); RecordInteraction(); Render();
    }

    private void SelectPluginView_Click(object sender, RoutedEventArgs e)
    {
        if (_demo || (sender as FrameworkElement)?.Tag is not string key) return;
        var view = _plugins?.Views.FirstOrDefault(view => view.StableKey == key);
        if (view is null) return;
        _settings.PluginViewBindings ??= new(StringComparer.Ordinal);
        if (SelectedPluginView(view.Slot)?.StableKey == key) _settings.PluginViewBindings.Remove(view.Slot);
        else { _settings.EnablePluginViews = true; _settings.PluginViewBindings[view.Slot] = key; }
        _settings.Save(); RecordInteraction(); Render(); e.Handled = true;
    }

    private void TogglePluginViews_Click(object sender, RoutedEventArgs e)
    {
        if (_demo) return;
        _settings.EnablePluginViews = !_settings.EnablePluginViews;
        _settings.Save(); RecordInteraction(); Render(); e.Handled = true;
    }

    private void RestoreBuiltinViews()
    {
        _settings.EnablePluginViews = false;
        if (!_demo) _settings.Save();
        _activePluginTabKey = null; _pluginsTab = false;
        ChangeView(IslandView.ControlCenter);
    }

    private void OpenBuiltinPluginManagement()
    {
        _forceBuiltinPluginManagement = true; ChangeView(IslandView.PluginSettings);
    }

    private void SendPluginContexts(PluginView? view)
    {
        if (view is null || _exampleMode || _plugins is null) return;
        object data = view.Slot switch
        {
            "media.page" => new { sessions = OrderedSessions.Take(8).Select(session => new
                { session.SessionId, AppName = ShortText(session.AppName, 80), Title = ShortText(session.Title, 160), Artist = ShortText(session.Artist, 120), session.IsPlaying,
                    session.CanTogglePlayPause, session.CanGoNext, session.CanGoPrevious }).ToArray() },
            "notifications.page" => new { notifications = NotificationHistory.Take(8).Select(item => new
                { item.Id, AppName = ShortText(item.AppName, 80), Title = _settings.HideContent ? "新通知" : ShortText(item.Title, 160),
                    Body = _settings.HideContent ? "内容已隐藏" : item.Body[..Math.Min(item.Body.Length, 240)], item.CreatedAt }).ToArray() },
            _ => new { quiet = _settings.Quiet, hideContent = _settings.HideContent, autoCollapseSeconds = _settings.AutoCollapseSeconds }
        };
        string key = view.PluginId + ":" + view.Slot;
        string content = JsonSerializer.Serialize(data);
        if (_pluginContextKeys.TryGetValue(key, out var previous) && previous == content) return;
        _pluginContextKeys[key] = content;
        _ = _plugins.SendContextAsync(view.PluginId, view.Slot, data);
    }

    private void DisposePluginViews()
    {
        ActivityTabs.LayoutUpdated -= ActivityTabs_LayoutUpdated;
        _activityTabsNeedCenter = false;
        _mergedRingCache.Clear();
        foreach (var presenter in new[] { PluginIdleLeft, PluginIdleRight, PluginIdleContent, PluginStandalone, ActivityOverrideContent, PageOverrideContent }) presenter.Dispose();
        _measureLeft.Dispose(); _measureRight.Dispose(); _measureCenter.Dispose(); _measureStandalone.Dispose();
    }
    private static string ShortText(string value, int limit) => value[..Math.Min(value.Length, limit)];
}
