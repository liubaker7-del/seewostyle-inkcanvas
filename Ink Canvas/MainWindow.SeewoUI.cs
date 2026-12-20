using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        // ---------- Seewo 风格 UI 状态 ----------
        private const double SeewoBottomMargin = 10;
        private const double SeewoPanelGap = 16;

        private enum FbActive { None, Cursor, Pen, Erase, Select, Line, Shape, Undo, More }
        private FbActive _fbActive = FbActive.Cursor;
        private FbActive _fbActiveBeforeMore = FbActive.Cursor;
        private FbActive _fbActiveBeforeErase = FbActive.Cursor;
        private int _shapeModeBeforeErase = 0;
        private bool _penPanelOpen = false;
        private bool _morePanelOpen = false;
        private bool _clearSliderOpen = false;
        private bool _seewoUiInit = false;
        private bool _seewoIntercepted = false;
        private bool _toolbarHiddenForSeewo = false;
        private int _penTab = 0; // 0 色板 1 图案
        private readonly SeewoInterceptPolicy _seewoPolicy = new SeewoInterceptPolicy();
        private DispatcherTimer _seewoTimer;
        private DispatcherTimer _eraseLongPressTimer;
        private bool _erasePressing = false;
        private bool _eraseLongPressTriggered = false;
        private bool _clearDragging = false;
        private double _clearDragStartX = 0;
        private double _clearKnobStartX = 0;
        private bool _seewoPptMode;
        private bool _seewoPptModeKnown;
        private int _seewoCurrentMode = -1;
        private bool _wasInDesktopMode = true;
        private bool _seewoBarCollapsed = false;
        private int _seewoVisibleStreak = 0;
        private int _seewoHiddenStreak = 0;
        private bool _userExpandedDuringSeewo = false;

        private int _desktopColorIndex = 0;
        private Color? _desktopCustomColor = null;
        private int _blackboardColorIndex = 11;
        private Color? _blackboardCustomColor = null;

        private Border _customColorPreview;
        private Border _customColorOuterBorder;
        private TextBlock _customColorLabel;
        private UIElement _customColorCheck;

        private Button _moreFingerBtn;
        private Button _moreInkToShapeBtn;

        internal int InkColorIndex = 0;
        private double _fbBarWidth = 0;
        internal Color? CustomInkColor = null;

        // ---------- 初始化 ----------
        private void InitSeewoUI()
        {
            if (_seewoUiInit) return;
            _seewoUiInit = true;

            BuildPenPanel();
            BuildMorePanel();

            // 宽度变化（PPT 按钮/退回希沃显隐）时自动重新底部居中
            if (SeewoBarRoot != null)
            {
                SeewoBarRoot.SizeChanged += (s, e) => CenterSeewoBar();
            }

            UpdateSeewoBarMode();
            UpdateSeewoBackButton();
            UpdateFbActive(FbActive.Cursor);
            UpdateWidthRings(SeewoPalette.WidthIndex(InkWidthSlider != null ? InkWidthSlider.Value : 5));

            // 监听旧栏 Margin 仅用于感知 PPT 模式切换（不再用旧栏坐标拖动新底栏）
            try
            {
                var d = DependencyPropertyDescriptor.FromProperty(MarginProperty, typeof(FrameworkElement));
                if (d != null) d.AddValueChanged(ViewboxFloatingBar, (s, e) => SyncSeewoBarFromLegacy());
            }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }

            CenterSeewoBar();

            _seewoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _seewoTimer.Tick += SeewoTimer_Tick;
            _seewoTimer.Start();
        }

        /// <summary>获取当前窗口所在屏幕的物理边界与工作区（转换为窗口局部 WPF DIP 坐标）。</summary>
        private void GetCurrentScreenBounds(out Rect screenBounds, out Rect workArea)
        {
            double scaleX = 1.0, scaleY = 1.0;
            try
            {
                var src = PresentationSource.FromVisual(this);
                if (src?.CompositionTarget != null)
                {
                    scaleX = src.CompositionTarget.TransformFromDevice.M11;
                    scaleY = src.CompositionTarget.TransformFromDevice.M22;
                }
            }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }

            System.Windows.Forms.Screen scr = null;
            try
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                    scr = System.Windows.Forms.Screen.FromHandle(hwnd);
            }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
            if (scr == null) scr = System.Windows.Forms.Screen.PrimaryScreen;

            if (scr != null)
            {
                double winLeft = double.IsNaN(Left) ? 0 : Left;
                double winTop = double.IsNaN(Top) ? 0 : Top;
                if (WindowState == WindowState.Maximized)
                {
                    winLeft = scr.Bounds.Left * scaleX;
                    winTop = scr.Bounds.Top * scaleY;
                }
                screenBounds = new Rect(
                    scr.Bounds.Left * scaleX - winLeft,
                    scr.Bounds.Top * scaleY - winTop,
                    scr.Bounds.Width * scaleX,
                    scr.Bounds.Height * scaleY);
                workArea = new Rect(
                    scr.WorkingArea.Left * scaleX - winLeft,
                    scr.WorkingArea.Top * scaleY - winTop,
                    scr.WorkingArea.Width * scaleX,
                    scr.WorkingArea.Height * scaleY);
            }
            else
            {
                screenBounds = new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
                workArea = SystemParameters.WorkArea;
            }
        }

        /// <summary>始终把新底栏居中于当前屏幕底部；桌面模式下位于任务栏顶部（WorkArea）。</summary>
        private void CenterSeewoBar()
        {
            try
            {
                if (SeewoBarRoot == null) return;
                if (SeewoBarRoot.ActualWidth <= 0)
                {
                    SeewoBarRoot.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                }
                double barW = SeewoBarRoot.ActualWidth > 0 ? SeewoBarRoot.ActualWidth : (SeewoBarRoot.DesiredSize.Width > 0 ? SeewoBarRoot.DesiredSize.Width : _fbBarWidth);
                double barH = SeewoBarRoot.ActualHeight > 0 ? SeewoBarRoot.ActualHeight : (SeewoBarRoot.DesiredSize.Height > 0 ? SeewoBarRoot.DesiredSize.Height : 64);
                if (barW > 0) _fbBarWidth = barW;

                GetCurrentScreenBounds(out Rect screenBounds, out Rect work);
                double left, top;
                bool isDesktop = !IsPptMode && currentMode == 0;
                if (isDesktop)
                {
                    left = work.Left + (work.Width - barW) / 2;
                    top = work.Bottom - barH - SeewoBottomMargin;
                }
                else
                {
                    left = screenBounds.Left + (screenBounds.Width - barW) / 2;
                    top = screenBounds.Bottom - barH - SeewoBottomMargin;
                }

                var cur = SeewoBarRoot.Margin;
                if (Math.Abs(cur.Left - left) > 0.5 || Math.Abs(cur.Top - top) > 0.5)
                    SeewoBarRoot.Margin = new Thickness(left, top, 0, 0);
            }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
        }

        private void SyncSeewoBarFromLegacy()
        {
            try
            {
                bool ppt = IsPptMode;
                if (!_seewoPptModeKnown || ppt != _seewoPptMode || currentMode != _seewoCurrentMode)
                {
                    _seewoPptModeKnown = true;
                    _seewoPptMode = ppt;
                    _seewoCurrentMode = currentMode;
                    UpdateSeewoBarMode();
                }
                else
                {
                    CenterSeewoBar();
                }
            }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
        }

        /// <summary>给动态生成的 Button 套用统一白底悬停模板，防止 iNKORE 默认样式悬停变白。</summary>
        private static ControlTemplate _seewoHoverBtnTemplate;
        private void ApplySeewoHoverTemplate(Button btn)
        {
            if (btn == null) return;
            if (_seewoHoverBtnTemplate == null)
            {
                var template = new ControlTemplate(typeof(Button));
                var bdFactory = new FrameworkElementFactory(typeof(Border), "Bd");
                bdFactory.SetValue(Border.BackgroundProperty, Brushes.Transparent);
                bdFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
                bdFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

                var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
                cpFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                cpFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
                bdFactory.AppendChild(cpFactory);
                template.VisualTree = bdFactory;

                var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, BrushFromHex("#FFE8E8E8"), "Bd"));
                template.Triggers.Add(hoverTrigger);

                var pressTrigger = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
                pressTrigger.Setters.Add(new Setter(Border.BackgroundProperty, BrushFromHex("#FFD8D8D8"), "Bd"));
                template.Triggers.Add(pressTrigger);

                var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
                disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "Bd"));
                template.Triggers.Add(disabledTrigger);

                _seewoHoverBtnTemplate = template;
            }
            btn.Template = _seewoHoverBtnTemplate;
            btn.Cursor = Cursors.Hand;
        }

        // ---------- 色板面板 ----------
        private void BuildPenPanel()
        {
            PenWidthHost.Children.Clear();
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                var btn = new Button { Width = 52, Height = 52, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Tag = i };
                ApplySeewoHoverTemplate(btn);
                var g = new Grid();
                var ring = new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(26), BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent, Name = "WidthRing" + i };
                var dot = new Ellipse { Fill = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                dot.Width = dot.Height = new double[] { 4, 7, 11 }[i];
                g.Children.Add(ring); g.Children.Add(dot);
                btn.Content = g;
                btn.Click += (s, e) => { SelectInkWidth(idx); };
                PenWidthHost.Children.Add(btn);
            }

            PenSwatchHost.Children.Clear();
            string[] swatchNames = new[] { "红色", "黑色", "橙色", "黄色", "靛紫", "蓝色", "深绿", "亮绿", "玫红", "青蓝", "棕灰", "白色" };
            for (int r = 0; r < 3; r++)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                for (int c = 0; c < 4; c++)
                {
                    int idx = r * 4 + c;
                    bool isWhite = idx == 11;
                    var sw = new Border
                    {
                        Width = 68,
                        Height = 44,
                        CornerRadius = new CornerRadius(4),
                        Background = BrushFromHex(SeewoPalette.Colors[idx]),
                        Margin = new Thickness(0, 0, 6, 0),
                        BorderThickness = new Thickness(isWhite ? 1 : 2),
                        BorderBrush = isWhite ? BrushFromHex("#FFCCCCCC") : Brushes.Transparent,
                        Tag = idx,
                        Cursor = Cursors.Hand,
                        ToolTip = idx < swatchNames.Length ? swatchNames[idx] : null
                    };
                    sw.MouseLeftButtonDown += (s, e) => { SelectInkColor(idx, persist: true); };
                    row.Children.Add(sw);
                }
                PenSwatchHost.Children.Add(row);
            }

            if (BtnCustomColor != null)
            {
                ApplySeewoHoverTemplate(BtnCustomColor);
                BtnCustomColor.Background = Brushes.Transparent;
                BtnCustomColor.Padding = new Thickness(0);
                BtnCustomColor.HorizontalContentAlignment = HorizontalAlignment.Stretch;

                _customColorOuterBorder = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    BorderBrush = BrushFromHex("#FFE4E4E4"),
                    Background = BrushFromHex("#FFF5F5F5"),
                    Padding = new Thickness(10, 0, 10, 0),
                    Height = 30,
                    MinWidth = 286
                };
                var customGrid = new Grid { VerticalAlignment = VerticalAlignment.Center };
                var customLeft = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                _customColorPreview = new Border
                {
                    Width = 16,
                    Height = 16,
                    CornerRadius = new CornerRadius(4),
                    BorderThickness = new Thickness(1),
                    BorderBrush = BrushFromHex("#FFCCCCCC"),
                    Background = Brushes.Transparent,
                    Margin = new Thickness(0, 0, 6, 0),
                    Visibility = Visibility.Collapsed
                };
                _customColorLabel = new TextBlock
                {
                    Text = "自定义颜色...",
                    FontSize = 12,
                    Foreground = BrushFromHex("#FF333333"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                customLeft.Children.Add(_customColorPreview);
                customLeft.Children.Add(_customColorLabel);
                customGrid.Children.Add(customLeft);

                var checkBadge = new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(9),
                    Background = BrushFromHex("#FF14BE7D"),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = Visibility.Collapsed
                };
                try
                {
                    checkBadge.Child = new iNKORE.UI.WPF.Modern.Controls.SymbolIcon
                    {
                        Symbol = iNKORE.UI.WPF.Modern.Controls.Symbol.Accept,
                        FontSize = 10,
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }
                catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
                _customColorCheck = checkBadge;
                customGrid.Children.Add(checkBadge);
                _customColorOuterBorder.Child = customGrid;
                BtnCustomColor.Content = _customColorOuterBorder;
            }

            PenTabPatternHost.Children.Clear();
            var pats = new (string name, string tooltip, string resource, int mode)[]
            {
                ("Line", "直线", "Line", 1),
                ("DashedLine", "虚线", "DashedLine", 8),
                ("DotLine", "点线", "DotLine", 18),
                ("ArrowLine", "箭头线", "ArrowLine", 2),
                ("ParallelLine", "平行线", "ParallelLine", 15),
                ("Rectangle", "矩形", "Rectangle", 3),
                ("Circle", "圆形", "Circle", 5),
                ("Ellipse", "椭圆", "Ellipse", 4),
                ("RectangleCenter", "中心矩形", "RectangleCenter", 19),
                ("EllipseCenter", "中心椭圆", "EllipseCenter", 16),
                ("Coordinate1", "坐标系", "Coordinate1", 11),
                ("Hyperbola", "双曲线", "Hyperbola", 24),
            };
            for (int r = 0; r < 3; r++)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                for (int c = 0; c < 4; c++)
                {
                    int idx = r * 4 + c;
                    int mode = pats[idx].mode;
                    var b = new Button { Width = 84, Height = 62, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Tag = mode, ToolTip = pats[idx].tooltip };
                    ApplySeewoHoverTemplate(b);
                    var bd = new Border
                    {
                        Width = 76,
                        Height = 54,
                        CornerRadius = new CornerRadius(8),
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(1),
                        BorderBrush = Brushes.Transparent
                    };
                    try
                    {
                        var img = new Image { Width = 34, Height = 34, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                        var res = TryFindResource("DrawShapeImageSource." + pats[idx].resource) as ImageSource;
                        if (res != null) img.Source = res;
                        bd.Child = img;
                    }
                    catch (Exception ex) { LogHelper.NewLog("BuildPenPanel.PatternIcon:" + pats[idx].resource, ex); }
                    b.Content = bd;
                    b.Click += (s, e) => { EnterShapeMode(mode, fromPattern: true); };
                    row.Children.Add(b);
                }
                PenTabPatternHost.Children.Add(row);
            }

            var extraHost = new StackPanel { Orientation = Orientation.Vertical, Visibility = Visibility.Collapsed };
            var extraPats = new (string name, string tooltip, string resource, int mode)[]
            {
                ("Coordinate2", "坐标系 2", "Coordinate2", 12),
                ("Coordinate3", "坐标系 3", "Coordinate3", 13),
                ("Coordinate4", "坐标系 4", "Coordinate4", 14),
                ("Coordinate5", "坐标系 5", "Coordinate5", 17),
                ("DashedCircle", "虚线圆", "DashedCircle", 23),
                ("EllipseCenterWithFocalPoint", "焦点椭圆", "EllipseCenterWithFocalPoint", 10),
                ("HyperbolaWithFocalPoint", "焦点双曲线", "HyperbolaWithFocalPoint", 25),
                ("Parabola1", "抛物线 1", "Parabola", 20),
                ("Parabola2", "抛物线 2", "Parabola", 21),
                ("ParabolaWithFocalPoint", "焦点抛物线", "ParabolaWithFocalPoint", 22),
                ("Cylinder", "圆柱", "Cylinder", 6),
                ("Cone", "圆锥", "Cone", 7),
                ("Cuboid", "长方体", "Cuboid", 9),
            };
            for (int i = 0; i < extraPats.Length; i += 4)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                for (int c = 0; c < 4 && (i + c) < extraPats.Length; c++)
                {
                    var ep = extraPats[i + c];
                    int mode = ep.mode;
                    var b = new Button { Width = 84, Height = 62, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Tag = mode, ToolTip = ep.tooltip };
                    ApplySeewoHoverTemplate(b);
                    var bd = new Border
                    {
                        Width = 76,
                        Height = 54,
                        CornerRadius = new CornerRadius(8),
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(1),
                        BorderBrush = Brushes.Transparent
                    };
                    try
                    {
                        var img = new Image { Width = 34, Height = 34, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                        var res = TryFindResource("DrawShapeImageSource." + ep.resource) as ImageSource;
                        if (res != null) img.Source = res;
                        bd.Child = img;
                    }
                    catch (Exception ex) { LogHelper.NewLog("BuildPenPanel.ExtraPatternIcon:" + ep.resource, ex); }
                    b.Content = bd;
                    b.Click += (s, e) => { EnterShapeMode(mode, fromPattern: true); };
                    row.Children.Add(b);
                }
                extraHost.Children.Add(row);
            }
            PenTabPatternHost.Children.Add(extraHost);

            var moreShapesText = new TextBlock { Text = "更多形状...", FontSize = 13, Foreground = BrushFromHex("#FF333333"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var moreShapesBtn = new Button
            {
                Height = 34,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Background = BrushFromHex("#FFF5F5F5"),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 4, 0, 0),
                Content = moreShapesText
            };
            ApplySeewoHoverTemplate(moreShapesBtn);
            moreShapesBtn.Click += (s, e) =>
            {
                bool expand = extraHost.Visibility != Visibility.Visible;
                extraHost.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
                moreShapesText.Text = expand ? "收起更多形状" : "更多形状...";
                PositionPanel(PenPanel, FbBtnPen);
            };
            PenTabPatternHost.Children.Add(moreShapesBtn);
        }

        private void PenDefaultColorRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            SelectInkColor(currentMode == 0 ? 0 : 11, persist: true);
        }

        private void BtnCustomColor_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                using (var dlg = new System.Windows.Forms.ColorDialog())
                {
                    var cur = inkCanvas.DefaultDrawingAttributes.Color;
                    dlg.Color = System.Drawing.Color.FromArgb(cur.R, cur.G, cur.B);
                    dlg.FullOpen = true;
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        var col = Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B);
                        inkCanvas.DefaultDrawingAttributes.Color = col;
                        CustomInkColor = col;
                        InkColorIndex = -1;
                        RememberCurrentModeColor(currentMode != 0, -1, col);
                        if (Settings.Canvas != null)
                        {
                            Settings.Canvas.InkColorIndex = -1;
                            Settings.Canvas.CustomInkColor = col.ToString();
                            SaveSettingsToFile();
                        }
                        ColorSwitchCheck();
                        UpdateSwatchSelection(-1);
                        UpdateCustomColorButtonState(true, col);
                        if (PenDefaultColorCheck != null) PenDefaultColorCheck.Visibility = Visibility.Collapsed;
                    }
                }
            }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
        }

        private void UpdateCustomColorButtonState(bool isActive, Color? color)
        {
            if (_customColorPreview != null)
            {
                if (color.HasValue)
                {
                    _customColorPreview.Background = new SolidColorBrush(color.Value);
                    _customColorPreview.Visibility = Visibility.Visible;
                }
                else
                {
                    _customColorPreview.Visibility = Visibility.Collapsed;
                }
            }
            if (_customColorOuterBorder != null)
            {
                _customColorOuterBorder.BorderBrush = isActive ? BrushFromHex("#FF14BE7D") : BrushFromHex("#FFE4E4E4");
                _customColorOuterBorder.BorderThickness = new Thickness(isActive ? 2 : 1);
                _customColorOuterBorder.Background = isActive ? BrushFromHex("#FFE6F7F0") : BrushFromHex("#FFF5F5F5");
            }
            if (_customColorCheck != null)
                _customColorCheck.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
            if (_customColorLabel != null)
                _customColorLabel.Foreground = isActive ? BrushFromHex("#FF0F8C5C") : BrushFromHex("#FF333333");
            if (BtnCustomColor != null && color.HasValue && isActive)
                BtnCustomColor.ToolTip = $"自定义颜色：{color.Value}";
            else if (BtnCustomColor != null)
                BtnCustomColor.ToolTip = null;
        }

        private static string GetShapeModeLabel(int mode)
        {
            switch (mode)
            {
                case 1: return "直线";
                case 2: return "箭头线";
                case 3: return "矩形";
                case 4: return "椭圆";
                case 5: return "圆形";
                case 8: return "虚线";
                case 11: return "坐标系";
                case 15: return "平行线";
                case 16: return "中心椭圆";
                case 18: return "点线";
                case 19: return "中心矩形";
                case 6: return "圆柱";
                case 7: return "圆锥";
                case 9: return "长方体";
                case 10: return "焦点椭圆";
                case 12: return "坐标系 2";
                case 13: return "坐标系 3";
                case 14: return "坐标系 4";
                case 17: return "坐标系 5";
                case 20: return "抛物线 1";
                case 21: return "抛物线 2";
                case 22: return "焦点抛物线";
                case 23: return "虚线圆";
                case 24: return "双曲线";
                case 25: return "焦点双曲线";
                default: return "划线";
            }
        }

        private void UpdatePatternSelectionInContainer(Panel container, int activeMode)
        {
            if (container == null) return;
            foreach (var child in container.Children)
            {
                if (child is Button btn && btn.Tag is int mode && btn.Content is Border bd)
                {
                    bool selected = activeMode != 0 && mode == activeMode;
                    bd.Background = selected ? BrushFromHex("#FFE6F7F0") : Brushes.Transparent;
                    bd.BorderBrush = selected ? BrushFromHex("#FF14BE7D") : Brushes.Transparent;
                }
                else if (child is Panel subPanel)
                {
                    UpdatePatternSelectionInContainer(subPanel, activeMode);
                }
            }
        }

        private void UpdatePatternSelection(int activeMode)
        {
            UpdatePatternSelectionInContainer(PenTabPatternHost, activeMode);
            if (FbBtnLine != null)
            {
                FbBtnLine.ToolTip = activeMode != 0 ? "当前：" + GetShapeModeLabel(activeMode) : "划线";
            }
        }

        private void EnterShapeMode(int mode, bool fromPattern = false)
        {
            HideSeewoPanels();
            EnsureInkCanvasInteractive();
            forceEraser = true;
            drawingShapeMode = mode;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.Cursor = null;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            isLongPressSelected = true;
            lastMouseDownSender = null;
            UpdatePatternSelection(mode);
            UpdateFbActive(fromPattern ? FbActive.Pen : FbActive.Line);
        }

        private Brush BrushFromHex(string hex)
        {
            try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch { return Brushes.Black; }
        }

        // ---------- 更多面板（3×3 对称 9 个真实可用工具） ----------
        private void BuildMorePanel()
        {
            MoreHost.Children.Clear();
            _moreFingerBtn = null;
            _moreInkToShapeBtn = null;
            var items = new (string label, string symbol, Action act)[]
            {
                ("计时", "Clock", () => BtnCountdownTimer_Click(null, null)),
                ("抽奖", "Shuffle", () => BtnRand_Click(null, null)),
                ("截图", "Cut", () => BtnScreenshot_Click(BtnScreenshot, null)),
                ("清屏", "Delete", () => { BtnClear_Click(BtnClear, null); ApplySeewoCursorMode(); }),
                ("保存墨迹", "Save", () => SaveInkCanvasStrokes(true)),
                ("打开墨迹", "OpenFile", () => { lastBorderMouseDownObject = null; SymbolIconOpenStrokes_MouseUp(null, null); }),
                ("墨迹回放", "Play", () => { lastBorderMouseDownObject = null; GridInkReplayButton_MouseUp(null, null); }),
                ("手指模式", "TouchPointer", () =>
                {
                    if (ToggleSwitchModeFinger != null)
                    {
                        ToggleSwitchModeFinger.IsOn = !ToggleSwitchModeFinger.IsOn;
                        ShowNotification(ToggleSwitchModeFinger.IsOn ? "手指模式已开启" : "手指模式已关闭");
                    }
                }),
                ("墨迹识别", "Repair", () =>
                {
                    if (ToggleSwitchEnableInkToShape != null)
                    {
                        ToggleSwitchEnableInkToShape.IsOn = !ToggleSwitchEnableInkToShape.IsOn;
                        ShowNotification(ToggleSwitchEnableInkToShape.IsOn ? "墨迹识别已开启" : "墨迹识别已关闭");
                    }
                }),
            };
            int col = 0; StackPanel row = null;
            foreach (var it in items)
            {
                if (col % 3 == 0) { row = new StackPanel { Orientation = Orientation.Horizontal }; MoreHost.Children.Add(row); }
                var btn = new Button
                {
                    Width = 116,
                    Height = 68,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(0)
                };
                ApplySeewoHoverTemplate(btn);
                var bd = new Border
                {
                    Width = 108,
                    Height = 60,
                    CornerRadius = new CornerRadius(8),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    BorderBrush = Brushes.Transparent
                };
                var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                var fg = BrushFromHex("#FF333333");
                UIElement iconEl = null;
                try
                {
                    iconEl = new iNKORE.UI.WPF.Modern.Controls.SymbolIcon
                    {
                        Symbol = (iNKORE.UI.WPF.Modern.Controls.Symbol)Enum.Parse(typeof(iNKORE.UI.WPF.Modern.Controls.Symbol), it.symbol),
                        FontSize = 22,
                        Foreground = fg
                    };
                }
                catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
                if (iconEl != null) sp.Children.Add(iconEl);
                sp.Children.Add(new TextBlock
                {
                    Text = it.label,
                    FontSize = 11,
                    Foreground = fg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 0)
                });
                bd.Child = sp;
                btn.Content = bd;
                if (it.label == "手指模式") _moreFingerBtn = btn;
                else if (it.label == "墨迹识别") _moreInkToShapeBtn = btn;
                var act = it.act;
                btn.Click += (s, e) => { HideSeewoPanels(); act(); };
                row.Children.Add(btn);
                col++;
            }
            SyncMorePanelToggleStates();
        }

        private void SyncMorePanelToggleStates()
        {
            ApplyMoreToggleVisual(_moreFingerBtn, "手指模式", ToggleSwitchModeFinger != null && ToggleSwitchModeFinger.IsOn);
            ApplyMoreToggleVisual(_moreInkToShapeBtn, "墨迹识别", ToggleSwitchEnableInkToShape != null && ToggleSwitchEnableInkToShape.IsOn);
        }

        private void ApplyMoreToggleVisual(Button btn, string baseLabel, bool isOn)
        {
            if (btn == null || !(btn.Content is Border bd)) return;
            var fg = isOn ? BrushFromHex("#FF0F8C5C") : BrushFromHex("#FF333333");
            bd.Background = isOn ? BrushFromHex("#FFE6F7F0") : Brushes.Transparent;
            bd.BorderBrush = isOn ? BrushFromHex("#FF14BE7D") : Brushes.Transparent;
            btn.ToolTip = isOn ? $"{baseLabel}：已开启（点击关闭）" : $"{baseLabel}：已关闭（点击开启）";
            if (bd.Child is StackPanel sp)
            {
                foreach (var child in sp.Children)
                {
                    if (child is iNKORE.UI.WPF.Modern.Controls.SymbolIcon icon) icon.Foreground = fg;
                    else if (child is TextBlock tb)
                    {
                        tb.Foreground = fg;
                        tb.Text = isOn ? $"{baseLabel} · 开" : baseLabel;
                    }
                }
            }
        }



        // ---------- 底栏容量/模式 ----------
        private bool IsPptMode => BtnPPTSlideShowEnd != null && BtnPPTSlideShowEnd.Visibility == Visibility.Visible;

        private void UpdateSeewoBarMode()
        {
            if (FbBtnLine == null) return;
            _seewoCurrentMode = currentMode;
            bool inBlackboard = currentMode != 0;
            bool isDesktopNow = !IsPptMode && !inBlackboard;
            bool returnedToDesktop = !_wasInDesktopMode && isDesktopNow;
            _wasInDesktopMode = isDesktopNow;
            var pptVis = IsPptMode ? Visibility.Visible : Visibility.Collapsed;
            var lineVis = (IsPptMode || inBlackboard) ? Visibility.Visible : Visibility.Collapsed;
            var pptNavVis = (IsPptMode && !inBlackboard) ? Visibility.Visible : Visibility.Collapsed;
            if (!_seewoBarCollapsed)
            {
                FbBtnLine.Visibility = lineVis;
                FbBtnUndo.Visibility = lineVis;
                FbBtnExitShow.Visibility = pptVis;
            }

            if (FbBtnBlackboardText != null)
                FbBtnBlackboardText.Text = inBlackboard ? "退出" : "黑板";

            if (SeewoBarStack != null && FbBtnBlackboard != null && FbBtnMore != null && FbBtnSelect != null)
            {
                var curIdx = SeewoBarStack.Children.IndexOf(FbBtnBlackboard);
                if (inBlackboard)
                {
                    var moreIdx = SeewoBarStack.Children.IndexOf(FbBtnMore);
                    if (curIdx >= 0 && moreIdx >= 0 && curIdx != moreIdx - 1)
                    {
                        SeewoBarStack.Children.Remove(FbBtnBlackboard);
                        moreIdx = SeewoBarStack.Children.IndexOf(FbBtnMore);
                        SeewoBarStack.Children.Insert(moreIdx, FbBtnBlackboard);
                    }
                }
                else
                {
                    var targetIdx = SeewoBarStack.Children.IndexOf(FbBtnSelect) + 1;
                    if (curIdx >= 0 && targetIdx >= 0 && curIdx != targetIdx)
                    {
                        SeewoBarStack.Children.Remove(FbBtnBlackboard);
                        targetIdx = SeewoBarStack.Children.IndexOf(FbBtnSelect) + 1;
                        SeewoBarStack.Children.Insert(targetIdx, FbBtnBlackboard);
                    }
                }
            }

            if (StackPanelPPTLocalNav != null) StackPanelPPTLocalNav.Visibility = pptNavVis;
            if (StackPanelPPTRightNav != null) StackPanelPPTRightNav.Visibility = pptNavVis;

            // 保持鼠标/笔状态在 PPT ↔ 桌面切换时严格一致（不出现选中鼠标却还能画）
            if (returnedToDesktop)
            {
                ApplyClickThroughCursor(keepInkVisible: false);
                UpdateFbActive(FbActive.Cursor);
            }
            else if (_fbActive == FbActive.Cursor)
            {
                if (inBlackboard)
                {
                    if (inkCanvas != null)
                    {
                        inkCanvas.Visibility = Visibility.Visible;
                        inkCanvas.IsHitTestVisible = true;
                        inkCanvas.EditingMode = InkCanvasEditingMode.None;
                        inkCanvas.Cursor = Cursors.Arrow;
                    }
                }
                else
                {
                    ApplyClickThroughCursor(keepInkVisible: IsPptMode);
                }
            }
            else if (_fbActive == FbActive.Pen)
            {
                if (inkCanvas != null)
                {
                    inkCanvas.IsHitTestVisible = true;
                    inkCanvas.Visibility = Visibility.Visible;
                    inkCanvas.EditingMode = drawingShapeMode != 0 ? InkCanvasEditingMode.None : InkCanvasEditingMode.Ink;
                    inkCanvas.Cursor = null;
                }
            }
            else if (_fbActive == FbActive.Line || _fbActive == FbActive.Shape)
            {
                if (Main_Grid != null && Main_Grid.Background == Brushes.Transparent)
                {
                    Main_Grid.Background = new SolidColorBrush(StringToColor("#01FFFFFF"));
                }
                if (inkCanvas != null)
                {
                    inkCanvas.Visibility = Visibility.Visible;
                    inkCanvas.IsHitTestVisible = true;
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                    inkCanvas.Cursor = null;
                }
                if (drawingShapeMode == 0 && _fbActive == FbActive.Line)
                {
                    drawingShapeMode = 1;
                }
                forceEraser = true;
                isLongPressSelected = true;
            }

            SyncSeewoColorSelection();
            UpdateSeewoBackButton();
            CenterSeewoBar();
        }

        private void EnsureInkCanvasInteractive()
        {
            if (Main_Grid != null && Main_Grid.Background == Brushes.Transparent)
            {
                BtnHideInkCanvas_Click(BtnHideInkCanvas, null);
            }
            if (inkCanvas != null)
            {
                inkCanvas.Visibility = Visibility.Visible;
                inkCanvas.IsHitTestVisible = true;
            }
        }

        private void ApplyClickThroughCursor(bool keepInkVisible)
        {
            try
            {
                if (Main_Grid != null) Main_Grid.Background = Brushes.Transparent;
                if (inkCanvas != null)
                {
                    inkCanvas.IsHitTestVisible = false;
                    inkCanvas.Visibility = keepInkVisible ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
        }

        // ---------- 底栏按钮 ----------
        private void UpdateFbActive(FbActive a)
        {
            if (a == FbActive.Erase && _fbActive != FbActive.Erase)
            {
                var prev = _fbActive == FbActive.More ? _fbActiveBeforeMore : _fbActive;
                if (prev != FbActive.None && prev != FbActive.Undo && prev != FbActive.Erase)
                {
                    _fbActiveBeforeErase = prev;
                    _shapeModeBeforeErase = drawingShapeMode;
                }
            }
            _fbActive = a;
            if (a != FbActive.Line && a != FbActive.Shape && a != FbActive.More && drawingShapeMode == 0)
            {
                UpdatePatternSelection(0);
            }
            var dull = BrushFromHex("#FF333333");
            foreach (var kv in new (Button b, FbActive s)[]
            {
                (FbBtnCursor, FbActive.Cursor),
                (FbBtnPen, FbActive.Pen),
                (FbBtnErase, FbActive.Erase),
                (FbBtnSelect, FbActive.Select),
                (FbBtnLine, FbActive.Line),
                (FbBtnUndo, FbActive.Undo),
                (FbBtnMore, FbActive.More)
            })
            {
                if (kv.b == null) continue;
                var on = kv.s == a;
                kv.b.Tag = on ? "Active" : null;
                kv.b.Foreground = on ? Brushes.White : dull;
                try
                {
                    foreach (var c in FindChildren<TextBlock>(kv.b)) c.Foreground = on ? Brushes.White : dull;
                    foreach (var icon in FindChildren<iNKORE.UI.WPF.Modern.Controls.SymbolIcon>(kv.b)) icon.Foreground = on ? Brushes.White : dull;
                }
                catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
            }
        }

        private static IEnumerable<T> FindChildren<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) yield break;
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var ch = VisualTreeHelper.GetChild(root, i);
                if (ch is T t) yield return t;
                foreach (var x in FindChildren<T>(ch)) yield return x;
            }
        }

        private void InitSeewoStartupDrawState()
        {
            try
            {
                // 恢复粗细（兼容旧版任意数值：映射到最近的 细/中/粗 并回写记忆）
                double legacySliderVal = Settings.Canvas != null ? Settings.Canvas.InkWidth * 2.0 : 5.0;
                int widthIdx = SeewoPalette.WidthIndex(legacySliderVal);
                double snappedSliderVal = SeewoPalette.Widths[widthIdx];
                if (InkWidthSlider != null) InkWidthSlider.Value = snappedSliderVal;
                if (drawingAttributes != null)
                {
                    drawingAttributes.Width = snappedSliderVal / 2.0;
                    drawingAttributes.Height = snappedSliderVal / 2.0;
                }
                if (Settings.Canvas != null && Math.Abs(Settings.Canvas.InkWidth - snappedSliderVal / 2.0) > 0.001)
                {
                    Settings.Canvas.InkWidth = snappedSliderVal / 2.0;
                    SaveSettingsToFile();
                }
                UpdateWidthRings(widthIdx);

                // 恢复上次选中的颜色（桌面启动时若上次为黑板白色画笔，自动退回默认红色防隐形书写）
                bool restoredColor = false;
                if (Settings.Canvas != null)
                {
                    if (Settings.Canvas.InkColorIndex >= 0 && Settings.Canvas.InkColorIndex < SeewoPalette.Colors.Length)
                    {
                        if (Settings.Canvas.InkColorIndex == 11 && currentMode == 0)
                        {
                            SelectInkColor(0);
                            ShowNotification("检测到上次为白色画笔，已在桌面模式自动切回红色");
                        }
                        else
                        {
                            SelectInkColor(Settings.Canvas.InkColorIndex);
                        }
                        restoredColor = true;
                    }
                    else if (!string.IsNullOrEmpty(Settings.Canvas.CustomInkColor))
                    {
                        try
                        {
                            var col = (Color)ColorConverter.ConvertFromString(Settings.Canvas.CustomInkColor);
                            inkCanvas.DefaultDrawingAttributes.Color = col;
                            CustomInkColor = col;
                            InkColorIndex = -1;
                            RememberCurrentModeColor(currentMode != 0, -1, col);
                            ColorSwitchCheck();
                            UpdateSwatchSelection(-1);
                            UpdateCustomColorButtonState(true, col);
                            if (PenDefaultColorCheck != null) PenDefaultColorCheck.Visibility = Visibility.Collapsed;
                            restoredColor = true;
                        }
                        catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
                    }
                }
                if (!restoredColor)
                {
                    SelectInkColor(currentMode == 0 ? 0 : 11);
                }

                ApplySeewoCursorMode();
                CenterSeewoBar();
            }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
        }

        /// <summary>切换到鼠标模式（所有默认/兜底场景统一调用，保证 UI 高亮与 inkCanvas 状态严格一致）。</summary>
        private void ApplySeewoCursorMode()
        {
            drawingShapeMode = 0;
            forceEraser = false;
            isLongPressSelected = false;
            if (currentMode != 0)
            {
                // 黑板模式下切鼠标不退出黑板，仅切换为非书写指针状态
                if (inkCanvas != null)
                {
                    inkCanvas.Visibility = Visibility.Visible;
                    inkCanvas.IsHitTestVisible = true;
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                    inkCanvas.Cursor = Cursors.Arrow;
                }
            }
            else if (IsPptMode)
            {
                // PPT 放映切鼠标模式：允许穿透点击幻灯片，同时强制保留笔迹可见！
                ApplyClickThroughCursor(keepInkVisible: true);
            }
            else
            {
                ApplyClickThroughCursor(keepInkVisible: false);
            }
            UpdateFbActive(FbActive.Cursor);
        }

        private void FbBtnCursor_Click(object sender, RoutedEventArgs e)
        {
            HideSeewoPanels();
            if (currentMode == 0 && !IsPptMode)
            {
                SymbolIconCursor_Click(sender, e);
            }
            ApplySeewoCursorMode();
            UpdateSeewoBarMode();
        }

        private void FbBtnBlackboard_Click(object sender, RoutedEventArgs e)
        {
            HideSeewoPanels();
            try
            {
                bool wasBlackboard = currentMode != 0;
                RememberCurrentModeColor(wasBlackboard, InkColorIndex, CustomInkColor);

                if (Main_Grid.Background == Brushes.Transparent)
                {
                    BtnHideInkCanvas_Click(BtnHideInkCanvas, null);
                }
                BtnSwitch_Click(BtnSwitch, null);
                bool nowBlackboard = currentMode != 0;
                RestoreModeColor(nowBlackboard);
                ApplySeewoCursorMode();
            }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
            UpdateSeewoBarMode();
            CenterSeewoBar();
        }

        private void SetSeewoBarCollapsed(bool collapsed)
        {
            _seewoBarCollapsed = collapsed;
            var vis = collapsed ? Visibility.Collapsed : Visibility.Visible;
            if (collapsed)
            {
                HideSeewoPanels();
                if (FbBtnCursor != null) FbBtnCursor.Visibility = Visibility.Collapsed;
                if (FbBtnPen != null) FbBtnPen.Visibility = Visibility.Collapsed;
                if (FbBtnErase != null) FbBtnErase.Visibility = Visibility.Collapsed;
                if (FbBtnSelect != null) FbBtnSelect.Visibility = Visibility.Collapsed;
                if (FbBtnBlackboard != null) FbBtnBlackboard.Visibility = Visibility.Collapsed;
                if (FbBtnLine != null) FbBtnLine.Visibility = Visibility.Collapsed;
                if (FbBtnUndo != null) FbBtnUndo.Visibility = Visibility.Collapsed;
                if (FbBtnMore != null) FbBtnMore.Visibility = Visibility.Collapsed;
                if (FbBtnSettings != null) FbBtnSettings.Visibility = Visibility.Collapsed;
                if (FbBtnExitShow != null) FbBtnExitShow.Visibility = Visibility.Collapsed;
                if (StackPanelPPTLocalNav != null) StackPanelPPTLocalNav.Visibility = Visibility.Collapsed;
                if (StackPanelPPTRightNav != null) StackPanelPPTRightNav.Visibility = Visibility.Collapsed;
                if (SeewoEmojiIcon != null) SeewoEmojiIcon.Symbol = iNKORE.UI.WPF.Modern.Controls.Symbol.Emoji;
            }
            else
            {
                if (FbBtnCursor != null) FbBtnCursor.Visibility = vis;
                if (FbBtnPen != null) FbBtnPen.Visibility = vis;
                if (FbBtnErase != null) FbBtnErase.Visibility = vis;
                if (FbBtnSelect != null) FbBtnSelect.Visibility = vis;
                if (FbBtnBlackboard != null) FbBtnBlackboard.Visibility = vis;
                if (FbBtnMore != null) FbBtnMore.Visibility = vis;
                if (FbBtnSettings != null) FbBtnSettings.Visibility = vis;
                if (SeewoEmojiIcon != null) SeewoEmojiIcon.Symbol = iNKORE.UI.WPF.Modern.Controls.Symbol.Emoji2;
                UpdateSeewoBarMode();
            }
            CenterSeewoBar();
        }

        private void SeewoEmoji_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            bool willCollapse = !_seewoBarCollapsed;
            if (!willCollapse && _toolbarHiddenForSeewo)
                _userExpandedDuringSeewo = true;
            else if (willCollapse)
                _userExpandedDuringSeewo = false;
            SetSeewoBarCollapsed(willCollapse);
            e.Handled = true;
        }

        private void FbBtnLine_Click(object sender, RoutedEventArgs e)
        {
            EnterShapeMode(1);
        }

        private void FbBtnUndo_Click(object sender, RoutedEventArgs e)
        {
            BtnUndo_Click(BtnUndo, null);
        }

        private void FbBtnMore_Click(object sender, RoutedEventArgs e)
        {
            _morePanelOpen = !_morePanelOpen;
            PenPanel.Visibility = Visibility.Collapsed;
            _penPanelOpen = false;
            if (ClearSliderPanel != null) ClearSliderPanel.Visibility = Visibility.Collapsed;
            _clearSliderOpen = false;
            if (_morePanelOpen)
            {
                if (_fbActive != FbActive.More)
                    _fbActiveBeforeMore = _fbActive;
                SyncMorePanelToggleStates();
                MorePanel.Visibility = Visibility.Visible;
                PositionPanel(MorePanel, FbBtnMore);
                UpdateFbActive(FbActive.More);
            }
            else
            {
                MorePanel.Visibility = Visibility.Collapsed;
                UpdateFbActive(_fbActiveBeforeMore);
            }
        }

        private void FbBtnSettings_Click(object sender, RoutedEventArgs e)
        {
            HideSeewoPanels();
            BtnSettings_Click(BtnSettings, null);
        }

        private void FbBtnExitShow_Click(object sender, RoutedEventArgs e)
        {
            BtnPPTSlideShowEnd_Click(BtnPPTSlideShowEnd, null);
        }

        private void FbBtnBackToSeewo_Click(object sender, RoutedEventArgs e)
        {
            if (!_seewoIntercepted) return;
            bool launched = false;
            try
            {
                var exe = SeewoInterceptPolicy.FindSeewoExe();
                if (exe == null)
                {
                    MessageBox.Show("未找到“希沃白板 5”（EasiNote.exe）。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                if (currentMode != 0) BtnSwitch_Click(BtnSwitch, null);

                _seewoPolicy.GrantPass(0);
                var proc = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                launched = true;
                proc?.Dispose();
            }
            catch (Exception ex)
            {
                _seewoPolicy.ResetIfExited(0);
                LogHelper.NewLog("SeewoUI", ex);
                MessageBox.Show("启动“希沃白板 5”失败，请重试。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            if (launched)
            {
                _seewoIntercepted = false;
                UpdateSeewoBackButton();
                UpdateSeewoBarMode();
                HideSeewoPanels();
            }
        }

        // ---------- 橡皮滑动清除笔迹 (ClearSliderPanel) ----------
        private void ToggleClearSlider()
        {
            if (_clearSliderOpen)
                HideSeewoPanels();
            else
                OpenClearSlider();
        }

        private void OpenClearSlider()
        {
            if (ClearSliderPanel == null) return;
            if (_fbActive != FbActive.Erase)
            {
                var prev = _fbActive == FbActive.More ? _fbActiveBeforeMore : _fbActive;
                if (prev != FbActive.None && prev != FbActive.Undo && prev != FbActive.Erase)
                {
                    _fbActiveBeforeErase = prev;
                    _shapeModeBeforeErase = drawingShapeMode;
                }
            }
            _penPanelOpen = false;
            _morePanelOpen = false;
            PenPanel.Visibility = Visibility.Collapsed;
            MorePanel.Visibility = Visibility.Collapsed;
            ResetClearSliderKnob();
            _clearSliderOpen = true;
            ClearSliderPanel.Visibility = Visibility.Visible;
            PositionPanel(ClearSliderPanel, FbBtnErase);
        }

        private void ResetClearSliderKnob()
        {
            if (ClearSliderKnob != null)
                ClearSliderKnob.Margin = new Thickness(2, 0, 0, 0);
        }

        private void FbBtnErase_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _erasePressing = true;
            _eraseLongPressTriggered = false;
            if (_eraseLongPressTimer == null)
            {
                _eraseLongPressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _eraseLongPressTimer.Tick += (s, args) =>
                {
                    _eraseLongPressTimer.Stop();
                    if (_erasePressing)
                    {
                        _eraseLongPressTriggered = true;
                        OpenClearSlider();
                    }
                };
            }
            _eraseLongPressTimer.Stop();
            _eraseLongPressTimer.Start();
        }

        private void FbBtnErase_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _erasePressing = false;
            _eraseLongPressTimer?.Stop();
        }

        private void FbBtnErase_MouseLeave(object sender, MouseEventArgs e)
        {
            _erasePressing = false;
            _eraseLongPressTimer?.Stop();
        }

        private void ClearSliderKnob_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ClearSliderKnob == null || ClearSliderTrack == null) return;
            _clearDragging = true;
            _clearDragStartX = e.GetPosition(ClearSliderTrack).X;
            _clearKnobStartX = ClearSliderKnob.Margin.Left;
            ClearSliderKnob.CaptureMouse();
            e.Handled = true;
        }

        private void ClearSliderKnob_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_clearDragging || ClearSliderKnob == null || ClearSliderTrack == null) return;
            double maxX = Math.Max(0, ClearSliderTrack.ActualWidth - ClearSliderKnob.ActualWidth - 4);
            double x = _clearKnobStartX + (e.GetPosition(ClearSliderTrack).X - _clearDragStartX);
            if (x < 2) x = 2;
            if (x > maxX + 2) x = maxX + 2;
            ClearSliderKnob.Margin = new Thickness(x, 0, 0, 0);
        }

        private void ClearSliderKnob_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_clearDragging || ClearSliderKnob == null || ClearSliderTrack == null) return;
            _clearDragging = false;
            ClearSliderKnob.ReleaseMouseCapture();
            double maxX = Math.Max(1, ClearSliderTrack.ActualWidth - ClearSliderKnob.ActualWidth - 4);
            double currentX = ClearSliderKnob.Margin.Left - 2;
            if (currentX >= maxX * 0.8)
            {
                BtnClear_Click(BtnClear, null);
                RestorePreviousToolAfterClear();
                ResetClearSliderKnob();
                HideSeewoPanels();
            }
            else
            {
                ResetClearSliderKnob();
            }
            e.Handled = true;
        }

        private void RestorePreviousToolAfterClear()
        {
            switch (_fbActiveBeforeErase)
            {
                case FbActive.Pen:
                    if (_shapeModeBeforeErase != 0)
                        EnterShapeMode(_shapeModeBeforeErase, fromPattern: true);
                    else
                        BtnPen_Click(BtnPen, null);
                    break;
                case FbActive.Line:
                case FbActive.Shape:
                    EnterShapeMode(_shapeModeBeforeErase != 0 ? _shapeModeBeforeErase : 1, fromPattern: _fbActiveBeforeErase == FbActive.Shape);
                    break;
                case FbActive.Select:
                    EnsureInkCanvasInteractive();
                    forceEraser = true;
                    drawingShapeMode = 0;
                    inkCanvas.IsManipulationEnabled = false;
                    inkCanvas.EditingMode = InkCanvasEditingMode.Select;
                    UpdateFbActive(FbActive.Select);
                    break;
                case FbActive.Cursor:
                default:
                    ApplySeewoCursorMode();
                    break;
            }
        }

        // ---------- 面板显示 ----------
        private void PositionPanel(FrameworkElement panel, FrameworkElement anchor = null)
        {
            try
            {
                if (panel == null || SeewoPanelCanvas == null || SeewoBarRoot == null) return;
                CenterSeewoBar();

                double constrainedW = !double.IsNaN(panel.Width) && panel.Width > 0 ? panel.Width : double.PositiveInfinity;
                panel.Measure(new Size(constrainedW, double.PositiveInfinity));
                panel.UpdateLayout();

                double barLeft = SeewoBarRoot.Margin.Left;
                double barTop = SeewoBarRoot.Margin.Top;
                double barH = SeewoBarRoot.ActualHeight > 0 ? SeewoBarRoot.ActualHeight : 64;
                double panelH = panel.DesiredSize.Height > 0 ? panel.DesiredSize.Height : (panel.ActualHeight > 0 ? panel.ActualHeight : 200);
                double panelW = panel.DesiredSize.Width > 0 ? panel.DesiredSize.Width : (panel.ActualWidth > 0 ? panel.ActualWidth : 400);

                double left = barLeft;
                if (anchor != null && anchor.IsVisible && anchor.ActualWidth > 0)
                {
                    try
                    {
                        var anchorCenter = anchor.TranslatePoint(new Point(anchor.ActualWidth / 2, 0), SeewoPanelCanvas);
                        left = anchorCenter.X - panelW / 2;
                    }
                    catch { left = barLeft; }
                }
                GetCurrentScreenBounds(out Rect screenBounds, out Rect _);
                if (left + panelW > screenBounds.Right - 12) left = screenBounds.Right - panelW - 12;
                if (left < screenBounds.Left + 12) left = screenBounds.Left + 12;

                double top = barTop - panelH - SeewoPanelGap;
                if (top < screenBounds.Top + 8) top = barTop + barH + SeewoPanelGap;

                System.Windows.Controls.Canvas.SetLeft(panel, left);
                System.Windows.Controls.Canvas.SetTop(panel, top);
            }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
        }

        private void ShowPenPanel(int tab = 0, bool fromShape = false)
        {
            _penPanelOpen = true;
            _morePanelOpen = false;
            _clearSliderOpen = false;
            MorePanel.Visibility = Visibility.Collapsed;
            if (ClearSliderPanel != null) ClearSliderPanel.Visibility = Visibility.Collapsed;
            PenPanel.Visibility = Visibility.Visible;
            SyncSeewoColorSelection();
            UpdateWidthRings(SeewoPalette.WidthIndex(InkWidthSlider != null ? InkWidthSlider.Value : 5));
            PositionPanel(PenPanel, FbBtnPen);
            SetPenTab(tab, animate: false);
            UpdateFbActive(fromShape ? FbActive.Shape : FbActive.Pen);
        }

        private void SetPenTab(int tab, bool animate = true)
        {
            _penTab = tab;
            PenTabColorHost.Visibility = tab == 0 ? Visibility.Visible : Visibility.Collapsed;
            PenTabPatternHost.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed;
            PenTabColorText.FontWeight = tab == 0 ? FontWeights.Bold : FontWeights.Normal;
            PenTabPatternText.FontWeight = tab == 1 ? FontWeights.Bold : FontWeights.Normal;
            UpdatePenTabIndicator(tab, animate);
        }

        private void UpdatePenTabIndicator(int tab, bool animate)
        {
            try
            {
                if (PenTabIndicator == null || PenTabHeaderHost == null) return;
                var transform = PenTabIndicator.RenderTransform as TranslateTransform;
                if (transform == null)
                {
                    transform = new TranslateTransform();
                    PenTabIndicator.RenderTransform = transform;
                }
                PenTabHeaderHost.UpdateLayout();
                var activeBtn = tab == 0 ? PenTabColor : PenTabPattern;
                if (activeBtn == null) return;
                double targetX = activeBtn.TranslatePoint(new Point(0, 0), PenTabHeaderHost).X;
                double targetW = activeBtn.ActualWidth > 0 ? activeBtn.ActualWidth : 36;
                if (animate)
                {
                    var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
                    transform.BeginAnimation(TranslateTransform.XProperty,
                        new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
                    PenTabIndicator.BeginAnimation(WidthProperty,
                        new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
                }
                else
                {
                    transform.BeginAnimation(TranslateTransform.XProperty, null);
                    PenTabIndicator.BeginAnimation(WidthProperty, null);
                    transform.X = targetX;
                    PenTabIndicator.Width = targetW;
                }
            }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
        }

        private void PenTabColor_Click(object sender, RoutedEventArgs e) { SetPenTab(0, true); }
        private void PenTabPattern_Click(object sender, RoutedEventArgs e) { SetPenTab(1, true); }

        private void HideSeewoPanels()
        {
            if (!_seewoUiInit) return;
            bool wasMoreOpen = _morePanelOpen;
            _penPanelOpen = false;
            _morePanelOpen = false;
            _clearSliderOpen = false;
            PenPanel.Visibility = Visibility.Collapsed;
            MorePanel.Visibility = Visibility.Collapsed;
            if (ClearSliderPanel != null) ClearSliderPanel.Visibility = Visibility.Collapsed;
            if (wasMoreOpen && _fbActive == FbActive.More)
            {
                UpdateFbActive(_fbActiveBeforeMore);
            }
        }

        // ---------- 粗细 ----------
        private void SelectInkWidth(int idx)
        {
            try { InkWidthSlider.Value = SeewoPalette.Widths[idx]; }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
            UpdateWidthRings(idx);
        }

        private void UpdateWidthRings(int idx)
        {
            for (int i = 0; i < 3; i++)
            {
                var ring = PenWidthHost.Children[i] != null ? ((Grid)((Button)PenWidthHost.Children[i]).Content).Children[0] as Border : null;
                if (ring != null) ring.BorderBrush = i == idx ? BrushFromHex("#FF14BE7D") : Brushes.Transparent;
            }
        }

        // ---------- 颜色 ----------
        private void RememberCurrentModeColor(bool inBlackboard, int idx, Color? custom)
        {
            if (inBlackboard)
            {
                _blackboardColorIndex = idx;
                _blackboardCustomColor = idx < 0 ? custom : null;
            }
            else
            {
                _desktopColorIndex = idx;
                _desktopCustomColor = idx < 0 ? custom : null;
            }
        }

        private void RestoreModeColor(bool inBlackboard)
        {
            int idx = inBlackboard ? _blackboardColorIndex : _desktopColorIndex;
            Color? custom = inBlackboard ? _blackboardCustomColor : _desktopCustomColor;
            if (idx >= 0 && idx < SeewoPalette.Colors.Length)
            {
                SelectInkColor(idx);
            }
            else if (custom.HasValue)
            {
                inkCanvas.DefaultDrawingAttributes.Color = custom.Value;
                CustomInkColor = custom.Value;
                InkColorIndex = -1;
                ColorSwitchCheck();
                UpdateSwatchSelection(-1);
                UpdateCustomColorButtonState(true, custom.Value);
                if (PenDefaultColorCheck != null) PenDefaultColorCheck.Visibility = Visibility.Collapsed;
            }
            else
            {
                SelectInkColor(inBlackboard ? 11 : 0);
            }
        }

        private void SelectInkColor(int idx, bool persist = false)
        {
            InkColorIndex = idx;
            var col = (Color)ColorConverter.ConvertFromString(SeewoPalette.Colors[idx]);
            if (idx == 11) col = (Color)ColorConverter.ConvertFromString("#FFFEFEFE");
            inkCanvas.DefaultDrawingAttributes.Color = col;
            int legacy = SeewoPalette.MapToLegacyInkColor(idx);
            if (legacy >= 0) { inkColor = legacy; CustomInkColor = null; }
            else { CustomInkColor = col; }
            RememberCurrentModeColor(currentMode != 0, idx, CustomInkColor);
            if (persist && Settings.Canvas != null)
            {
                Settings.Canvas.InkColorIndex = idx;
                Settings.Canvas.CustomInkColor = null;
                SaveSettingsToFile();
            }
            ColorSwitchCheck();
            UpdateSwatchSelection(idx);
            UpdateCustomColorButtonState(false, CustomInkColor);
            if (PenDefaultColorCheck != null)
                PenDefaultColorCheck.Visibility = (idx == (currentMode == 0 ? 0 : 11)) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateSwatchSelection(int idx)
        {
            if (PenSwatchHost == null) return;
            foreach (var row in PenSwatchHost.Children)
            {
                foreach (var ch in ((StackPanel)row).Children)
                {
                    if (ch is Border bd)
                    {
                        int swIdx = (int)bd.Tag;
                        if (swIdx == idx)
                        {
                            bd.BorderBrush = BrushFromHex("#FF14BE7D");
                            bd.BorderThickness = new Thickness(2);
                        }
                        else if (swIdx == 11)
                        {
                            bd.BorderBrush = BrushFromHex("#FFCCCCCC");
                            bd.BorderThickness = new Thickness(1);
                        }
                        else
                        {
                            bd.BorderBrush = Brushes.Transparent;
                            bd.BorderThickness = new Thickness(2);
                        }
                    }
                }
            }
        }

        private void SyncSeewoColorSelection()
        {
            try
            {
                if (inkCanvas == null || inkCanvas.DefaultDrawingAttributes == null) return;
                var cur = inkCanvas.DefaultDrawingAttributes.Color;
                int matched = -1;
                for (int i = 0; i < SeewoPalette.Colors.Length; i++)
                {
                    var p = (Color)ColorConverter.ConvertFromString(SeewoPalette.Colors[i]);
                    if (i == 11)
                    {
                        if (cur.R >= 253 && cur.G >= 253 && cur.B >= 253)
                        {
                            matched = 11;
                            break;
                        }
                    }
                    else if (cur.R == p.R && cur.G == p.G && cur.B == p.B)
                    {
                        matched = i;
                        break;
                    }
                }
                InkColorIndex = matched;
                UpdateSwatchSelection(matched);
                UpdateCustomColorButtonState(matched == -1, matched == -1 ? (Color?)cur : CustomInkColor);
                if (PenDefaultColorCheck != null)
                    PenDefaultColorCheck.Visibility = (matched == (currentMode == 0 ? 0 : 11)) ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
        }

        // ---------- 希沃白板5 静默拦截 ----------
        private void SetSeewoToolbarHiddenForSeewo(bool hidden)
        {
            if (_toolbarHiddenForSeewo == hidden) return;
            _toolbarHiddenForSeewo = hidden;
            if (SeewoBarRoot != null) SeewoBarRoot.Visibility = Visibility.Visible;
            SetSeewoBarCollapsed(hidden);
        }

        private void UpdateSeewoVisibilityDebounced(bool seewoVisible)
        {
            if (seewoVisible)
            {
                _seewoVisibleStreak++;
                _seewoHiddenStreak = 0;
                if (_seewoVisibleStreak >= 2 && !_userExpandedDuringSeewo)
                    SetSeewoToolbarHiddenForSeewo(true);
            }
            else
            {
                _seewoHiddenStreak++;
                _seewoVisibleStreak = 0;
                if (_seewoHiddenStreak >= 2)
                {
                    _userExpandedDuringSeewo = false;
                    SetSeewoToolbarHiddenForSeewo(false);
                }
            }
        }

        private void SeewoTimer_Tick(object sender, EventArgs e)
        {
            try
            {
                var procs = Process.GetProcessesByName("EasiNote");
                if (procs.Length == 0)
                {
                    _seewoPolicy.ResetIfExited(0);
                    _seewoVisibleStreak = 0;
                    _seewoHiddenStreak = 0;
                    _userExpandedDuringSeewo = false;
                    if (_toolbarHiddenForSeewo) SetSeewoToolbarHiddenForSeewo(false);
                    if (_seewoIntercepted && currentMode == 0)
                    {
                        _seewoIntercepted = false;
                        UpdateSeewoBackButton();
                    }
                    return;
                }
                if (!Settings.Automation.IsAutoKillEasiNote)
                {
                    if (_seewoIntercepted)
                    {
                        _seewoIntercepted = false;
                        UpdateSeewoBackButton();
                    }
                    bool seewoVisible = SeewoInterceptPolicy.IsSeewoVisible(procs);
                    foreach (var p in procs) p.Dispose();
                    UpdateSeewoVisibilityDebounced(seewoVisible);
                    return;
                }
                int pid = procs[0].Id;
                if (!_seewoPolicy.ShouldKill(pid))
                {
                    bool seewoVisible = SeewoInterceptPolicy.IsSeewoVisible(procs);
                    foreach (var p in procs) p.Dispose();
                    UpdateSeewoVisibilityDebounced(seewoVisible);
                    return;
                }
                bool killed = true;
                foreach (var p in procs)
                {
                    try
                    {
                        p.Kill();
                        p.WaitForExit(500);
                        if (!p.HasExited) killed = false;
                    }
                    catch (Exception ex)
                    {
                        killed = false;
                        LogHelper.NewLog("SeewoUI", ex);
                    }
                    finally { p.Dispose(); }
                }
                if (killed)
                {
                    _seewoPolicy.OnKilled();
                    try
                    {
                        if (Main_Grid.Background == Brushes.Transparent)
                        {
                            BtnHideInkCanvas_Click(BtnHideInkCanvas, null);
                        }
                        if (currentMode == 0)
                        {
                            BtnSwitch_Click(BtnSwitch, null);
                        }
                        // 确保黑板背景真正显示并前置窗口
                        currentMode = 1;
                        GridBackgroundCover.Visibility = Visibility.Visible;
                        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                        Topmost = true;
                        Activate();
                        SelectInkColor(11);
                        ApplySeewoCursorMode();
                    }
                    catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
                    _seewoIntercepted = true;
                    UpdateSeewoBarMode();
                }
            }
            catch (Exception ex) { LogHelper.NewLog("SeewoUI", ex); }
        }

        private void UpdateSeewoBackButton()
        {
            if (FbBtnBackToSeewo == null) return;
            FbBtnBackToSeewo.Visibility = _seewoIntercepted ? Visibility.Visible : Visibility.Collapsed;
            FbBtnBackToSeewo.IsEnabled = _seewoIntercepted;
            FbBtnBackToSeewo.Tag = _seewoIntercepted ? "Active" : null;
        }
    }
}
