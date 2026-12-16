using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Documents;

namespace PortfolioWatch
{
    public partial class MainWindow : Window
    {
        private const int GWL_STYLE = -16;
        private const int WS_MAXIMIZEBOX = 0x10000;
        private const IntPtr HWND_TOPMOST = (IntPtr)(-1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var hwnd = new WindowInteropHelper(this).Handle;
            var style = GetWindowLong(hwnd, GWL_STYLE);
            SetWindowLong(hwnd, GWL_STYLE, style & ~WS_MAXIMIZEBOX);
        }

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonDown(e);

            if (DataContext is ViewModels.MainViewModel vm)
            {
                var editingTab = vm.Tabs.FirstOrDefault(t => t.IsEditing);
                if (editingTab != null)
                {
                    var clickedElement = e.OriginalSource as DependencyObject;
                    bool isClickOnEditBox = false;

                    var current = clickedElement;
                    while (current != null)
                    {
                        if (current is System.Windows.Controls.TextBox tb && tb.DataContext == editingTab)
                        {
                            isClickOnEditBox = true;
                            break;
                        }

                        if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
                        {
                            current = VisualTreeHelper.GetParent(current);
                        }
                        else
                        {
                            current = LogicalTreeHelper.GetParent(current);
                        }
                    }

                    if (!isClickOnEditBox)
                    {
                        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox focusedTb &&
                            focusedTb.DataContext == editingTab)
                        {
                            focusedTb.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
                        }

                        editingTab.IsEditing = false;
                    }
                }
            }
        }

        private bool _isModalOpen;
        private bool _isFirstLoad = true;
        private DateTime _lastScrollClickTime = DateTime.MinValue;
        private DispatcherTimer _autoHideTimer;
        private DispatcherTimer _tabScrollTimer;
        private DispatcherTimer _topmostTimer;
        private int _scrollDirection = 0; // -1 left, 1 right
        private ScrollViewer? _headerScrollViewer;
        private PopupController _newsController = null!;
        private PopupController _earningsController = null!;
        private PopupController _optionsController = null!;
        private PopupController _insiderController = null!;
        private PopupController _rVolController = null!;
        private PopupController _momentumController = null!;

        public static readonly DependencyProperty IsPinnedProperty =
            DependencyProperty.Register("IsPinned", typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

        public bool IsPinned
        {
            get { return (bool)GetValue(IsPinnedProperty); }
            set { SetValue(IsPinnedProperty, value); }
        }

        public bool IsUserMoving { get; private set; }

        public MainWindow()
        {
            InitializeComponent();
            Loaded += MainWindow_Loaded;
            DataContextChanged += MainWindow_DataContextChanged;
            
            _autoHideTimer = new DispatcherTimer();
            _autoHideTimer.Interval = TimeSpan.FromMilliseconds(100);
            _autoHideTimer.Tick += (s, e) => 
            {
                if (!IsPinned && !_isModalOpen)
                {
                    // If mouse is over any notification popup, don't hide
                    if (NewsPopup.IsMouseOver || EarningsPopup.IsMouseOver || 
                        OptionsPopup.IsMouseOver || InsiderPopup.IsMouseOver || 
                        RVolPopup.IsMouseOver || MomentumPopup.IsMouseOver)
                    {
                        return;
                    }

                    _autoHideTimer.Stop();
                    this.Hide();
                }
            };

            this.MouseEnter += (s, e) => _autoHideTimer.Stop();
            this.MouseLeave += (s, e) => 
            {
                if (!IsPinned && !this.IsKeyboardFocusWithin && !_isModalOpen) _autoHideTimer.Start();
            };

            this.IsKeyboardFocusWithinChanged += (s, e) =>
            {
                if ((bool)e.NewValue)
                {
                    _autoHideTimer.Stop();
                }
                else
                {
                    if (_isFirstLoad) return;

                    if (!IsPinned && !this.IsMouseOver && !_isModalOpen)
                    {
                        _autoHideTimer.Start();
                    }
                }
            };

            _tabScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            _tabScrollTimer.Tick += TabScrollTimer_Tick;

            _topmostTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _topmostTimer.Tick += TopmostTimer_Tick;
            _topmostTimer.Start();

            _newsController = new PopupController(NewsPopup, 500);
            _earningsController = new PopupController(EarningsPopup, 500);
            _optionsController = new PopupController(OptionsPopup, 400);
            _insiderController = new PopupController(InsiderPopup, 400);
            _rVolController = new PopupController(RVolPopup, 400);
            _momentumController = new PopupController(MomentumPopup, 400);

            // Flag popups are separate top-level windows (StaysOpen). If the main window hides
            // (auto-hide, pin toggle, tray) while one is pinned open by a click, it would linger
            // over other apps. Close every popup whenever this window stops being visible.
            IsVisibleChanged += (s, e) => { if (e.NewValue is bool visible && !visible) CloseAllFlagPopups(); };
            Closing += (s, e) => CloseAllFlagPopups();
        }

        private void CloseAllFlagPopups()
        {
            foreach (var popup in new[] { NewsPopup, EarningsPopup, OptionsPopup, InsiderPopup, RVolPopup, MomentumPopup })
            {
                try { if (popup != null && popup.IsOpen) popup.IsOpen = false; } catch { }
            }
        }

        private void TopmostTimer_Tick(object? sender, EventArgs e)
        {
            // If the auto-hide timer is running, we are about to hide, so don't interfere
            if (_autoHideTimer.IsEnabled) return;

            // Avoid interfering with mouse tracking while the user is interacting with the window
            if (this.IsMouseOver) return;

            // Don't enforce topmost if the floating window context menu is open
            if (App.CurrentApp.FloatingWindow?.IsContextMenuOpen == true) return;

            // Don't enforce topmost if any popup is open (to prevent z-fighting)
            if (NewsPopup.IsOpen || EarningsPopup.IsOpen || OptionsPopup.IsOpen || InsiderPopup.IsOpen || RVolPopup.IsOpen || MomentumPopup.IsOpen) return;

            // Stand down while a full-screen topmost overlay from another process is in the
            // foreground (Snipping Tool Win+Shift+S, other capture tools, full-screen video).
            if (Helpers.ForegroundOverlay.IsFullScreenOverlayActive()) return;

            // Only enforce topmost if we are visible and not minimized
            if (this.Visibility == Visibility.Visible && this.WindowState != WindowState.Minimized)
            {
                // Enforce via P/Invoke to be sure, without activating (stealing focus)
                var hwnd = new WindowInteropHelper(this).Handle;
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            // Initial positioning will be handled by App.xaml.cs
            AnimateIn();
            Keyboard.ClearFocus();
            _isFirstLoad = false;

            // Configure Scroll Buttons for smooth slide
            var tabControl = this.FindName("MainTabControl") as TabControl;
            if (tabControl != null)
            {
                tabControl.SelectionChanged += MainTabControl_SelectionChanged;
                tabControl.PreviewMouseWheel += MainTabControl_PreviewMouseWheel;
                tabControl.ApplyTemplate();
                if (tabControl.Template.FindName("ScrollLeftButton", tabControl) is RepeatButton leftBtn)
                {
                    leftBtn.Interval = 20; // Fast repeat for smooth slide
                }
                if (tabControl.Template.FindName("ScrollRightButton", tabControl) is RepeatButton rightBtn)
                {
                    rightBtn.Interval = 20;
                }
            }
        }

        private void MainTabControl_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_headerScrollViewer == null)
            {
                var tabControl = sender as TabControl;
                if (tabControl != null)
                {
                    _headerScrollViewer = tabControl.Template.FindName("HeaderScrollViewer", tabControl) as ScrollViewer;
                }
            }

            if (_headerScrollViewer != null && _headerScrollViewer.IsMouseOver)
            {
                // Smooth scroll: e.Delta is usually 120.
                // We want a "nice smooth mouse scroll".
                double scrollAmount = e.Delta * 0.5;

                if (e.Delta > 0) // Wheel Up -> Scroll Left
                {
                    _headerScrollViewer.ScrollToHorizontalOffset(_headerScrollViewer.HorizontalOffset - Math.Abs(scrollAmount));
                }
                else // Wheel Down -> Scroll Right
                {
                    _headerScrollViewer.ScrollToHorizontalOffset(_headerScrollViewer.HorizontalOffset + Math.Abs(scrollAmount));
                }

                e.Handled = true;
            }
        }

        private void MainTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.OriginalSource is TabControl tabControl)
            {
                var item = tabControl.SelectedItem;
                if (item != null)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        var tabItem = tabControl.ItemContainerGenerator.ContainerFromItem(item) as TabItem;
                        if (tabItem == null) return;

                        if (_headerScrollViewer == null)
                        {
                            tabControl.ApplyTemplate();
                            _headerScrollViewer = tabControl.Template.FindName("HeaderScrollViewer", tabControl) as ScrollViewer;
                        }

                        if (_headerScrollViewer != null)
                        {
                            try
                            {
                                var transform = tabItem.TransformToAncestor(_headerScrollViewer);
                                var rect = transform.TransformBounds(new Rect(0, 0, tabItem.ActualWidth, tabItem.ActualHeight));

                                double newOffset = _headerScrollViewer.HorizontalOffset;
                                double padding = 5.0;

                                if (rect.Left < 0)
                                {
                                    newOffset += rect.Left - padding;
                                }
                                else if (rect.Right > _headerScrollViewer.ViewportWidth)
                                {
                                    newOffset += (rect.Right - _headerScrollViewer.ViewportWidth) + padding;
                                }

                                newOffset = Math.Max(0, Math.Min(newOffset, _headerScrollViewer.ScrollableWidth));

                                if (Math.Abs(newOffset - _headerScrollViewer.HorizontalOffset) > 1.0)
                                {
                                    _headerScrollViewer.ScrollToHorizontalOffset(newOffset);
                                }
                            }
                            catch (InvalidOperationException)
                            {
                                // Can happen if visual is not connected to source
                            }
                        }
                    }), DispatcherPriority.ContextIdle);
                }
            }
        }

        private void MainWindow_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is ViewModels.MainViewModel oldVm)
            {
                oldVm.RequestSearchFocus -= ViewModel_RequestSearchFocus;
                oldVm.RequestTaxStatusEdit -= ViewModel_RequestTaxStatusEdit;
                oldVm.RequestScrollToNewTab -= ViewModel_RequestScrollToNewTab;
            }

            if (e.NewValue is ViewModels.MainViewModel newVm)
            {
                newVm.RequestSearchFocus += ViewModel_RequestSearchFocus;
                newVm.RequestTaxStatusEdit += ViewModel_RequestTaxStatusEdit;
                newVm.RequestScrollToNewTab += ViewModel_RequestScrollToNewTab;
            }
        }

        private void ViewModel_RequestScrollToNewTab(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var tabControl = this.FindName("MainTabControl") as TabControl;
                if (tabControl != null)
                {
                    if (_headerScrollViewer == null)
                    {
                        tabControl.ApplyTemplate();
                        _headerScrollViewer = tabControl.Template.FindName("HeaderScrollViewer", tabControl) as ScrollViewer;
                    }

                    _headerScrollViewer?.ScrollToRightEnd();
                }
            }), DispatcherPriority.ContextIdle);
        }

        private void ViewModel_RequestTaxStatusEdit(object? sender, ViewModels.PortfolioTabViewModel tabVm)
        {
            var vm = sender as ViewModels.MainViewModel ?? DataContext as ViewModels.MainViewModel;
            if (vm == null) return;

            var dialog = new Views.TaxStatusEditWindow(vm.TaxCategories, tabVm.TaxAllocations);
            dialog.Owner = this;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;

            _isModalOpen = true;
            _autoHideTimer.Stop();
            tabVm.IsEditingTaxStatus = true;

            dialog.Closed += (s, args) =>
            {
                if (dialog.IsSaved)
                {
                    if (DataContext is ViewModels.MainViewModel vm)
                    {
                        vm.UpdateTabTaxAllocations(tabVm, dialog.ViewModel.GetAllocations());
                    }
                }

                tabVm.IsEditingTaxStatus = false;
                _isModalOpen = false;
                if (!IsPinned && !this.IsMouseOver && !this.IsKeyboardFocusWithin)
                {
                    _autoHideTimer.Start();
                }
            };

            dialog.Show();
        }

        private void ViewModel_RequestSearchFocus(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }), DispatcherPriority.Input);
        }

        private void SearchBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.MainViewModel vm)
            {
                if (vm.NewSymbol == "Dow Jones")
                {
                    vm.NewSymbol = string.Empty;
                }
            }
        }

        private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (DataContext is ViewModels.MainViewModel vm && !vm.IsSearchPopupOpen) return;
            if (SearchResultsList.Items.Count == 0) return;

            if (e.Key == Key.Down)
            {
                if (SearchResultsList.SelectedIndex < SearchResultsList.Items.Count - 1)
                {
                    SearchResultsList.SelectedIndex++;
                    SearchResultsList.ScrollIntoView(SearchResultsList.SelectedItem);
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                if (SearchResultsList.SelectedIndex > 0)
                {
                    SearchResultsList.SelectedIndex--;
                    SearchResultsList.ScrollIntoView(SearchResultsList.SelectedItem);
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                var selectedItem = SearchResultsList.SelectedItem;
                if (selectedItem == null && SearchResultsList.Items.Count > 0)
                {
                    selectedItem = SearchResultsList.Items[0];
                }

                if (selectedItem is Models.StockSearchResult result && DataContext is ViewModels.MainViewModel mainVm)
                {
                    mainVm.SelectSearchResultCommand.Execute(result);
                    e.Handled = true;
                }
            }
        }

        private void AnimateIn()
        {
            var anim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300));
            this.BeginAnimation(OpacityProperty, anim);
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            this.Hide();
        }

        private void MenuButton_Click(object sender, RoutedEventArgs e)
        {
            // Create/Find ContextMenu dynamically to avoid resource locking on the button
            var menu = (System.Windows.Controls.ContextMenu)FindResource("SharedContextMenu");
            menu.PlacementTarget = sender as UIElement;
            menu.DataContext = this.DataContext;

            // Ensure handlers are attached
            menu.Opened -= ContextMenu_Opened;
            menu.Opened += ContextMenu_Opened;
            menu.Closed -= ContextMenu_Closed;
            menu.Closed += ContextMenu_Closed;

            menu.IsOpen = true;
        }

        private void ContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            _autoHideTimer.Stop();
        }

        private void ContextMenu_Closed(object sender, RoutedEventArgs e)
        {
            // Clear focus from the menu button so IsKeyboardFocusWithin becomes false
            Keyboard.ClearFocus();

            if (!IsPinned && !this.IsMouseOver && !_isModalOpen)
            {
                _autoHideTimer.Start();
            }
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                IsUserMoving = true;
                try
                {
                    this.DragMove();
                }
                finally
                {
                    IsUserMoving = false;
                }
            }
        }

        public void CancelAutoHide()
        {
            _isModalOpen = true;
            _autoHideTimer.Stop();
        }

        public void StartAutoHide()
        {
            _isModalOpen = false;
            if (!IsPinned && !this.IsMouseOver && !this.IsKeyboardFocusWithin)
            {
                _autoHideTimer.Start();
            }
        }

        public void ShowPinningTooltip()
        {
            PinningTooltip.IsOpen = true;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (s, e) =>
            {
                PinningTooltip.IsOpen = false;
                timer.Stop();
            };
            timer.Start();
        }

        private void TitleTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                Keyboard.ClearFocus();
            }
        }

        private void SharesBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                // Explicitly update source to ensure value is committed before clearing focus
                if (sender is System.Windows.Controls.TextBox textBox)
                {
                    textBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
                }
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        }

        private void SharesBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.MainViewModel vm)
            {
                vm.IsEditingShares = true;
            }
        }

        private void SharesBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (DataContext is ViewModels.MainViewModel vm)
            {
                vm.IsEditingShares = false;
            }
        }

        private void SharesPlusButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Parent is Grid grid)
            {
                foreach (var child in grid.Children)
                {
                    if (child is TextBox textBox && textBox.Name == "SharesBox")
                    {
                        textBox.Focus();
                        break;
                    }
                }
            }
            e.Handled = true;
        }

        private void TabHeader_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (sender is System.Windows.Controls.TextBox textBox)
                {
                    textBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
                    if (textBox.DataContext is ViewModels.PortfolioTabViewModel tabVm)
                    {
                        tabVm.IsEditing = false;
                    }
                }
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        }

        private void TabHeader_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.TextBox textBox && 
                textBox.DataContext is ViewModels.PortfolioTabViewModel tabVm)
            {
                tabVm.IsEditing = false;
            }
        }

        private Point _startPoint;
        private bool _wasSelectedOnDown;
        private ViewModels.PortfolioTabViewModel? _draggedTab;
        private Helpers.DragAdorner? _dragAdorner;
        private Helpers.DragAdorner? _stockDragAdorner;
        private bool _isDragging;

        private void TabItem_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed && sender is System.Windows.Controls.TabItem tabItem)
            {
                Point position = e.GetPosition(null);

                if (!_isDragging)
                {
                    if (Math.Abs(position.X - _startPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||
                        Math.Abs(position.Y - _startPoint.Y) > SystemParameters.MinimumVerticalDragDistance)
                    {
                        if (tabItem.DataContext is ViewModels.PortfolioTabViewModel tab && !tab.IsAddButton)
                        {
                            _isDragging = true;
                            _draggedTab = tab;

                            var adornerLayer = AdornerLayer.GetAdornerLayer(tabItem);
                            if (adornerLayer != null)
                            {
                                _dragAdorner = new Helpers.DragAdorner(tabItem, tabItem, 0.7);
                                adornerLayer.Add(_dragAdorner);
                            }

                            tabItem.CaptureMouse();
                        }
                    }
                }
                else
                {
                    double offsetX = position.X - _startPoint.X;
                    double offsetY = position.Y - _startPoint.Y;
                    _dragAdorner?.UpdatePosition(offsetX, offsetY);

                    var tabControl = ItemsControl.ItemsControlFromItemContainer(tabItem) as TabControl;
                    if (tabControl != null)
                    {
                        if (_headerScrollViewer == null)
                        {
                            _headerScrollViewer = tabControl.Template.FindName("HeaderScrollViewer", tabControl) as ScrollViewer;
                        }

                        if (_headerScrollViewer != null)
                        {
                            Point posInScrollViewer = e.GetPosition(_headerScrollViewer);
                            if (posInScrollViewer.X < 20)
                            {
                                _scrollDirection = -1;
                                if (!_tabScrollTimer.IsEnabled) _tabScrollTimer.Start();
                            }
                            else if (posInScrollViewer.X > _headerScrollViewer.ViewportWidth - 20)
                            {
                                _scrollDirection = 1;
                                if (!_tabScrollTimer.IsEnabled) _tabScrollTimer.Start();
                            }
                            else
                            {
                                _scrollDirection = 0;
                                _tabScrollTimer.Stop();
                            }
                        }

                        Point posInTabControl = e.GetPosition(tabControl);
                            VisualTreeHelper.HitTest(tabControl, null, (result) =>
                            {
                                var targetTabItem = FindVisualParent<System.Windows.Controls.TabItem>(result.VisualHit);
                                if (targetTabItem != null && targetTabItem != tabItem)
                                {
                                    if (targetTabItem.DataContext is ViewModels.PortfolioTabViewModel targetTab)
                                    {
                                        if (DataContext is ViewModels.MainViewModel vm)
                                        {
                                            int targetIndex = vm.Tabs.IndexOf(targetTab);
                                            int sourceIndex = vm.Tabs.IndexOf(_draggedTab!);
                                            if (targetIndex != -1 && sourceIndex != -1 && targetIndex != sourceIndex)
                                            {
                                                vm.MoveTab(_draggedTab!, targetIndex);
                                            }
                                        }
                                    }
                                }
                                return HitTestResultBehavior.Continue;
                            }, new PointHitTestParameters(posInTabControl));
                    }
                }
            }
        }

        private void TabItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _startPoint = e.GetPosition(null);

            if (sender is System.Windows.Controls.TabItem tabItem &&
                tabItem.DataContext is ViewModels.PortfolioTabViewModel)
            {
                _wasSelectedOnDown = tabItem.IsSelected;
            }
        }

        private void TabItem_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDragging && sender is System.Windows.Controls.TabItem draggedItem)
            {
                _tabScrollTimer.Stop();
                draggedItem.ReleaseMouseCapture();
                if (_dragAdorner != null)
                {
                    AdornerLayer.GetAdornerLayer(draggedItem)?.Remove(_dragAdorner);
                    _dragAdorner = null;
                }
                _isDragging = false;
                _draggedTab = null;
                e.Handled = true;
                return;
            }

            if (sender is System.Windows.Controls.TabItem tabItem &&
                tabItem.DataContext is ViewModels.PortfolioTabViewModel tab &&
                !tab.IsAddButton)
            {
                Point position = e.GetPosition(null);
                bool isDrag = Math.Abs(position.X - _startPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||
                              Math.Abs(position.Y - _startPoint.Y) > SystemParameters.MinimumVerticalDragDistance;

                if (_wasSelectedOnDown && !isDrag)
                {
                    // Check if we clicked the delete button
                    if (e.OriginalSource is DependencyObject originalSource)
                    {
                        var parent = originalSource;
                        while (parent != null && parent != tabItem)
                        {
                            if (parent is System.Windows.Controls.Button)
                            {
                                return;
                            }
                            parent = VisualTreeHelper.GetParent(parent);
                        }
                    }

                    // Only enter edit mode if clicking the text block explicitly
                    if (!(e.OriginalSource is TextBlock))
                    {
                        return;
                    }

                    tab.IsEditing = true;

                    Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                    {
                        var textBox = FindVisualChild<System.Windows.Controls.TextBox>(tabItem);
                        if (textBox != null)
                        {
                            textBox.Focus();
                            try
                            {
                                // Place caret at click position instead of selecting all
                                var point = e.GetPosition(textBox);
                                int index = textBox.GetCharacterIndexFromPoint(point, true);
                                textBox.CaretIndex = index;
                            }
                            catch
                            {
                                textBox.SelectAll();
                            }
                        }
                    }));
                }
            }
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typedChild) return typedChild;

                var result = FindVisualChild<T>(child);
                if (result != null) return result;
            }
            return null;
        }

        private static T? FindVisualParent<T>(DependencyObject child) where T : DependencyObject
        {
            DependencyObject parentObject = VisualTreeHelper.GetParent(child);
            if (parentObject == null) return null;
            if (parentObject is T parent) return parent;
            return FindVisualParent<T>(parentObject);
        }

        private void ListViewItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.StockSearchResult result)
            {
                if (DataContext is ViewModels.MainViewModel vm)
                {
                    vm.SelectSearchResultCommand.Execute(result);
                    e.Handled = true;
                }
            }
        }

        private void ListView_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!e.Handled)
            {
                e.Handled = true;
                var eventArg = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta);
                eventArg.RoutedEvent = UIElement.MouseWheelEvent;
                eventArg.Source = sender;
                var parent = ((System.Windows.Controls.Control)sender).Parent as UIElement;
                parent?.RaiseEvent(eventArg);
            }
        }

        // Approximate US trading days that fit in one of Yahoo's per-bar intervals
        // for the given range. Used to scale the 100-day daily-average volume to a
        // per-bar baseline so the hover tooltip can express volume as a multiple
        // of the moving average (e.g. 1.23x avg). Mirrors the bucket-baseline
        // logic in SparklineVolumeBaseConverter but for the raw Yahoo bar size,
        // not the aggregated bucket size, since the tooltip shows the data point
        // sitting under the cursor.
        private static double TradingDaysPerYahooBar(string selectedRange)
        {
            switch (selectedRange)
            {
                case "1d":  return 1.0 / 78.0;       // 5m bar -> 78 bars per trading day
                case "5d":  return 1.0 / 26.0;       // 15m bar -> 26 bars per trading day
                case "1mo": return 1.0 / 6.5;        // 60m bar -> 6.5 bars per trading day
                case "3mo":
                case "6mo":
                case "1y":  return 1.0;              // 1d bar
                case "5y":  return 5.0;              // 1wk bar (~5 trading days)
                case "10y": return 21.0;             // 1mo bar (~21 trading days)
                default:    return 1.0 / 78.0;
            }
        }

        private void Graph_MouseMove(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement element)
            {
                var mousePos = e.GetPosition(element);
                UpdateGraphTooltip(element.DataContext, mousePos, element.ActualWidth, element);
            }
        }

        private void Graph_MouseLeave(object sender, MouseEventArgs e)
        {
            GraphTooltip.IsOpen = false;
        }

        // A click (not the end of a row drag) on a stock's graph opens its full MACD / RSI chart.
        private void Graph_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement element || element.DataContext is not Models.Stock stock) return;
            Point now = e.GetPosition(null);
            if (Math.Abs(now.X - _startPoint.X) > SystemParameters.MinimumHorizontalDragDistance || Math.Abs(now.Y - _startPoint.Y) > SystemParameters.MinimumVerticalDragDistance) return;
            GraphTooltip.IsOpen = false;
            if (DataContext is ViewModels.MainViewModel vm) vm.OpenTechnicalChartCommand.Execute(stock);
        }

        private void MomentumChartLink_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock && DataContext is ViewModels.MainViewModel vm)
            {
                MomentumPopup.IsOpen = false;
                vm.OpenTechnicalChartCommand.Execute(stock);
            }
        }

        /// <summary>
        /// The MACD / RSI part of the graph tooltip. When the pointer is on a signal marker
        /// or a trigger-price line (the overlay knows where it drew them) it shows that one
        /// in full: what, when, at what price, what it means. Otherwise it lists the prices
        /// to watch.
        /// </summary>
        private void FillSignalTooltip(object context, FrameworkElement target, Point mousePos)
        {
            TooltipSignals.Inlines.Clear();
            if (context is Models.Stock stock && stock.ChartSignals is { } signals && DataContext is ViewModels.MainViewModel vm)
            {
                var buy = (Brush)Application.Current.Resources["PositiveColorBrush"];
                var sell = (Brush)Application.Current.Resources["NegativeColorBrush"];
                var fg = (Brush)Application.Current.Resources["PrimaryForegroundBrush"];
                var dim = (Brush)Application.Current.Resources["SecondaryForegroundBrush"];
                void Line(string text, Brush brush, bool bold = false)
                {
                    if (TooltipSignals.Inlines.Count > 0) TooltipSignals.Inlines.Add(new LineBreak());
                    TooltipSignals.Inlines.Add(new Run(text) { Foreground = brush, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal });
                }

                void Strength(Helpers.SignalStrength strength, string note, Brush side)
                {
                    string word = strength == Helpers.SignalStrength.Strong ? "★ STRONG" : strength == Helpers.SignalStrength.Weak ? "Weak" : "Moderate";
                    Line($"{word}: {note}.", strength == Helpers.SignalStrength.Strong ? side : dim, strength == Helpers.SignalStrength.Strong);
                }

                var overlay = vm.ShowChartSignals ? (target as Panel)?.Children.OfType<Controls.RowSignalOverlay>().FirstOrDefault() : null;
                var ev = overlay?.EventAt(mousePos);
                var level = ev == null ? overlay?.LevelAt(mousePos) : null;

                if (ev != null)
                {
                    bool isBuy = ev.Side == Helpers.MomentumSide.Buy;
                    double since = ev.Price > 0 ? (signals.LastPrice - ev.Price) / ev.Price : 0;
                    string kind = ev.IsTrigger ? (isBuy ? "buy signal" : "sell signal") : (isBuy ? "buy zone" : "sell zone");
                    Line($"{(isBuy ? "▲" : "▼")} {ev.Title} · {kind}", isBuy ? buy : sell, true);
                    Line($"{ev.Date:ddd, MMM d} · closed at {ev.Price:C2}", fg);
                    Line($"Since then {since * 100:+0.0;-0.0;0.0}% (now {signals.LastPrice:C2})", dim);
                    Strength(ev.Strength, ev.StrengthNote, isBuy ? buy : sell);
                    Line(ev.Detail, dim);
                }
                else if (level != null)
                {
                    bool isBuy = level.Side == Helpers.MomentumSide.Buy;
                    string how = level.Active ? "now" : (level.Distance * 100).ToString("+0.0;-0.0;0.0") + "% from here";
                    Line($"{(isBuy ? "▲ BUY" : "▼ SELL")} {level.Price:C2} · {level.Title}", isBuy ? buy : sell, true);
                    Line($"{char.ToUpper(level.Rule[0])}{level.Rule.Substring(1)} ({how})", fg);
                    Strength(level.Strength, level.StrengthNote, isBuy ? buy : sell);
                    Line(level.Detail, dim);
                }
                else
                {
                    if (vm.ShowChartSignals)
                    {
                        foreach (var near in signals.Levels.Where(l => l.IsNear).Take(3))
                        {
                            bool isBuy = near.Side == Helpers.MomentumSide.Buy;
                            string how = near.Active ? "now" : (near.Distance * 100).ToString("+0.0;-0.0;0.0") + "%";
                            string rated = near.Strength == Helpers.SignalStrength.Strong ? "★ STRONG " : near.Strength == Helpers.SignalStrength.Weak ? "weak " : string.Empty;
                            Line($"{rated}{(isBuy ? "BUY" : "SELL")} {(near.Above ? "above" : "below")} {near.Price:C2} · {near.Title} ({how})",
                                 near.Strength == Helpers.SignalStrength.Weak ? dim : (isBuy ? buy : sell), near.Strength == Helpers.SignalStrength.Strong);
                        }
                        if (overlay?.LinesKind == "daily") Line("Thin lines: daily MACD (light) and its signal line (red)", dim);
                        else if (overlay?.LinesKind == "bars") Line("Thin lines: MACD of this graph's own bars (within the day)", dim);
                    }
                    Line("Click for the full MACD / RSI chart", dim);
                }
            }
            TooltipSignals.Visibility = TooltipSignals.Inlines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Pie_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock)
            {
                PieTooltipText.Text = $"{stock.PortfolioPercentage * 100:N2}% of portfolio";
                PieTooltip.PlacementTarget = element;
                PieTooltip.IsOpen = true;
            }
        }

        private void Pie_MouseLeave(object sender, MouseEventArgs e)
        {
            PieTooltip.IsOpen = false;
        }

        private void UpdateGraphTooltip(object context, Point mousePos, double actualWidth, FrameworkElement target)
        {
            if (actualWidth <= 0)
            {
                GraphTooltip.IsOpen = false;
                return;
            }

            List<double>? history = null;
            List<DateTime>? timestamps = null;
            List<double>? volumes = null;
            double dayProgress = 0;
            double previousClose = 0;
            string selectedRange = "1d";
            // Per-bar baseline: relativeStrength = volumes[i] / volumeBaseline.
            // For per-stock charts this is HundredDayAverageVolume scaled to the
            // current Yahoo bar interval. For the portfolio chart at 1D the data
            // source IntradayPortfolioVolumeRatio is already a ratio (baseline 1.0).
            double volumeBaseline = 0;

            if (DataContext is ViewModels.MainViewModel mainVm)
            {
                selectedRange = mainVm.SelectedRange;
            }

            if (context is Models.Stock stock)
            {
                history = stock.History;
                timestamps = stock.Timestamps;
                dayProgress = stock.DayProgress;
                previousClose = stock.PreviousClose;
                // Indexes (^GSPC, ^DJI, ^IXIC, etc.) have no volume bars on
                // their charts because Yahoo reports nonsense aggregates for the
                // index symbol itself. Keep tooltip parity with the chart: skip
                // populating volumes/baseline so the blue line stays hidden.
                bool isIndex = !string.IsNullOrEmpty(stock.Symbol) && stock.Symbol.StartsWith("^");
                if (!isIndex)
                {
                    volumes = stock.Volume;
                    if (stock.HundredDayAverageVolume > 0)
                    {
                        volumeBaseline = stock.HundredDayAverageVolume * TradingDaysPerYahooBar(selectedRange);
                    }
                }
            }
            else if (context is ViewModels.MainViewModel vm)
            {
                history = vm.PortfolioHistory;
                timestamps = vm.PortfolioTimestamps;
                dayProgress = vm.PortfolioDayProgress;
                previousClose = vm.PortfolioPreviousClose;
                // The portfolio aggregate volume only exists for the intraday
                // ratio series; PortfolioTimestamps == IntradayPortfolioTimestamps
                // when SelectedRange == "1d", so the indices line up. For other
                // ranges we leave volumes null and skip the volume tooltip.
                if (selectedRange == "1d")
                {
                    volumes = vm.IntradayPortfolioVolumeRatio;
                    volumeBaseline = vm.IntradayPortfolioVolumeBaseline;
                }
            }

            if (history == null || history.Count == 0 || dayProgress <= 0)
            {
                GraphTooltip.IsOpen = false;
                return;
            }

            // Calculate index
            double relativeX = mousePos.X / actualWidth;
            int index = -1;

            if (selectedRange == "1d" || timestamps == null || timestamps.Count != history.Count || timestamps.Count == 0)
            {
                // 1d Logic (Partial graph based on dayProgress)
                if (relativeX > dayProgress)
                {
                    GraphTooltip.IsOpen = false;
                    return;
                }
                index = (int)Math.Round((relativeX * (history.Count - 1)) / dayProgress);
            }
            else
            {
                // Non-1D: index-based mapping mirrors SparklineConverter's
                // index-based spacing (each Yahoo bar gets equal width on the
                // chart). Time-based mapping has been replaced because Yahoo
                // only returns bars during trading hours/days and the chart
                // compresses out the closed-market gaps.
                index = (int)Math.Round(relativeX * (history.Count - 1));
            }

            // Clamp index
            index = Math.Max(0, Math.Min(index, history.Count - 1));

            double price = history[index];
            double change = price - previousClose;
            double percent = previousClose != 0 ? (change / previousClose) : 0;

            // Update Tooltip
            TooltipPrice.Text = price.ToString("C2");
            TooltipPercent.Text = percent.ToString("+#0.00%;-#0.00%;0.00%");
            
            if (percent >= 0)
            {
                TooltipPercent.Foreground = (Brush)Application.Current.Resources["PositiveColorBrush"];
            }
            else
            {
                TooltipPercent.Foreground = (Brush)Application.Current.Resources["NegativeColorBrush"];
            }

            if (timestamps != null && index < timestamps.Count)
            {
                string format = "t"; // Default for 1d (ShortTime)
                
                if (selectedRange == "5d")
                {
                    format = "MM/dd HH:mm"; // Date + Time
                }
                else if (selectedRange != "1d")
                {
                    // 1mo, 1y, etc.
                    format = "d"; // ShortDate
                }

                TooltipTime.Text = timestamps[index].ToString(format);
                TooltipTime.Visibility = Visibility.Visible;
            }
            else
            {
                TooltipTime.Visibility = Visibility.Collapsed;
            }

            // Volume relative-strength: 1.00 = exactly the 100-day moving average
            // for a bar of equivalent duration. Hidden when no volume data is
            // available (e.g. indexes which Yahoo reports 0 volume for, or the
            // portfolio chart at non-1D where no aggregate volume exists).
            if (volumes != null && index < volumes.Count && volumeBaseline > 0)
            {
                double rawVolume = volumes[index];
                if (rawVolume > 0)
                {
                    double ratio = rawVolume / volumeBaseline;
                    TooltipVolume.Text = $"{ratio:0.00}\u00d7 avg vol";
                    TooltipVolume.Visibility = Visibility.Visible;
                }
                else
                {
                    TooltipVolume.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                TooltipVolume.Visibility = Visibility.Collapsed;
            }

            FillSignalTooltip(context, target, mousePos);

            GraphTooltip.PlacementTarget = target;
            GraphTooltip.Placement = PlacementMode.Relative;
            GraphTooltip.HorizontalOffset = mousePos.X + 15;
            GraphTooltip.VerticalOffset = mousePos.Y + 15;
            GraphTooltip.IsOpen = true;
        }

        private void NewsFlag_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock)
                _newsController.OnMouseEnterTarget(element, stock);
        }

        private void NewsFlag_MouseLeave(object sender, MouseEventArgs e)
        {
            _newsController.OnMouseLeaveTarget();
        }

        private void NewsFlag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock)
            {
                _newsController.OnMouseLeftButtonDownTarget(element, stock);
                e.Handled = true;
            }
        }

        private void NewsPopup_MouseEnter(object sender, MouseEventArgs e)
        {
            _newsController.OnMouseEnterPopup();
        }

        private void NewsPopup_MouseLeave(object sender, MouseEventArgs e)
        {
            _newsController.OnMouseLeavePopup();
        }

        private void EarningsFlag_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock)
                _earningsController.OnMouseEnterTarget(element, stock);
        }

        private void EarningsFlag_MouseLeave(object sender, MouseEventArgs e)
        {
            _earningsController.OnMouseLeaveTarget();
        }

        private void EarningsFlag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock)
            {
                _earningsController.OnMouseLeftButtonDownTarget(element, stock);
                e.Handled = true;
            }
        }

        private void EarningsPopup_MouseEnter(object sender, MouseEventArgs e)
        {
            _earningsController.OnMouseEnterPopup();
        }

        private void EarningsPopup_MouseLeave(object sender, MouseEventArgs e)
        {
            _earningsController.OnMouseLeavePopup();
        }

        // Options Flag Handlers
        private void OptionsFlag_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock)
                _optionsController.OnMouseEnterTarget(element, stock);
        }

        private void OptionsFlag_MouseLeave(object sender, MouseEventArgs e)
        {
            _optionsController.OnMouseLeaveTarget();
        }

        private void OptionsFlag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock)
            {
                _optionsController.OnMouseLeftButtonDownTarget(element, stock);
                e.Handled = true;
            }
        }

        private void OptionsPopup_MouseEnter(object sender, MouseEventArgs e)
        {
            _optionsController.OnMouseEnterPopup();
        }

        private void OptionsPopup_MouseLeave(object sender, MouseEventArgs e)
        {
            _optionsController.OnMouseLeavePopup();
        }

        // Insider Flag Handlers
        private void InsiderFlag_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock)
                _insiderController.OnMouseEnterTarget(element, stock);
        }

        private void InsiderFlag_MouseLeave(object sender, MouseEventArgs e)
        {
            _insiderController.OnMouseLeaveTarget();
        }

        private void InsiderFlag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock)
            {
                _insiderController.OnMouseLeftButtonDownTarget(element, stock);
                e.Handled = true;
            }
        }

        private void InsiderPopup_MouseEnter(object sender, MouseEventArgs e)
        {
            _insiderController.OnMouseEnterPopup();
        }

        private void InsiderPopup_MouseLeave(object sender, MouseEventArgs e)
        {
            _insiderController.OnMouseLeavePopup();
        }

        // RVOL Flag Handlers
        private void RVolFlag_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock)
                _rVolController.OnMouseEnterTarget(element, stock);
        }

        private void RVolFlag_MouseLeave(object sender, MouseEventArgs e)
        {
            _rVolController.OnMouseLeaveTarget();
        }

        private void RVolFlag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock)
            {
                _rVolController.OnMouseLeftButtonDownTarget(element, stock);
                e.Handled = true;
            }
        }

        private void RVolPopup_MouseEnter(object sender, MouseEventArgs e)
        {
            _rVolController.OnMouseEnterPopup();
        }

        private void RVolPopup_MouseLeave(object sender, MouseEventArgs e)
        {
            _rVolController.OnMouseLeavePopup();
        }

        private void MomentumFlag_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock)
                _momentumController.OnMouseEnterTarget(element, stock);
        }

        private void MomentumFlag_MouseLeave(object sender, MouseEventArgs e)
        {
            _momentumController.OnMouseLeaveTarget();
        }

        private void MomentumFlag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is Models.Stock stock)
            {
                _momentumController.OnMouseLeftButtonDownTarget(element, stock);
                e.Handled = true;
            }
        }

        private void MomentumPopup_MouseEnter(object sender, MouseEventArgs e)
        {
            _momentumController.OnMouseEnterPopup();
        }

        private void MomentumPopup_MouseLeave(object sender, MouseEventArgs e)
        {
            _momentumController.OnMouseLeavePopup();
        }

        private void TaxPie_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element && 
                element.DataContext is ViewModels.PortfolioTabViewModel tabVm &&
                DataContext is ViewModels.MainViewModel vm)
            {
                var dialog = new Views.TaxStatusEditWindow(vm.TaxCategories, tabVm.TaxAllocations);

                // Calculate position in logical units
                var source = PresentationSource.FromVisual(element);
                if (source != null)
                {
                    // Get bottom-left of the button in screen coordinates
                    Point screenBottomLeft = element.PointToScreen(new Point(0, element.ActualHeight));
                    
                    // Convert to logical units for Window positioning
                    Point logicalPos = source.CompositionTarget.TransformFromDevice.Transform(screenBottomLeft);
                    
                    dialog.Left = logicalPos.X;
                    dialog.Top = logicalPos.Y + 5; // 5px padding
                    dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                    dialog.Owner = this;
                }
                else
                {
                    // Fallback if visual source not found
                    dialog.Owner = this;
                    dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                }

                _isModalOpen = true;
                _autoHideTimer.Stop();
                tabVm.IsEditingTaxStatus = true;

                dialog.Closed += (s, args) =>
                {
                    if (dialog.IsSaved)
                    {
                        if (DataContext is ViewModels.MainViewModel vm)
                        {
                            vm.UpdateTabTaxAllocations(tabVm, dialog.ViewModel.GetAllocations());
                        }
                    }

                    tabVm.IsEditingTaxStatus = false;
                    _isModalOpen = false;
                    if (!IsPinned && !this.IsMouseOver && !this.IsKeyboardFocusWithin)
                    {
                        _autoHideTimer.Start();
                    }
                };

                dialog.Show();
                e.Handled = true;
            }
        }

        private void AggregateTaxPie_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element)
            {
                if (element.ToolTip is ToolTip toolTip)
                {
                    toolTip.DataContext = element.DataContext;
                    toolTip.PlacementTarget = element;
                    toolTip.IsOpen = true;
                    e.Handled = true;
                }
            }
        }

        private void AggregateTaxPie_MouseLeave(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement element)
            {
                if (element.ToolTip is ToolTip toolTip)
                {
                    toolTip.IsOpen = false;
                }
            }
        }

        private void PieChart_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element)
            {
                if (element.ToolTip is ToolTip toolTip)
                {
                    toolTip.IsOpen = true;
                    e.Handled = true;
                }
            }
        }

        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && DataContext is ViewModels.MainViewModel vm)
            {
                if (e.Delta > 0)
                    vm.UIScale = Math.Min(2.0, vm.UIScale + 0.1);
                else
                    vm.UIScale = Math.Max(0.5, vm.UIScale - 0.1);
                
                e.Handled = true;
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && DataContext is ViewModels.MainViewModel vm)
            {
                if (e.Key == Key.OemPlus || e.Key == Key.Add)
                {
                    vm.UIScale = Math.Min(2.0, vm.UIScale + 0.1);
                    e.Handled = true;
                }
                else if (e.Key == Key.OemMinus || e.Key == Key.Subtract)
                {
                    vm.UIScale = Math.Max(0.5, vm.UIScale - 0.1);
                    e.Handled = true;
                }
                else if (e.Key == Key.D0 || e.Key == Key.NumPad0)
                {
                    vm.UIScale = 1.0;
                    e.Handled = true;
                }
            }
        }

        private void TabScrollTimer_Tick(object? sender, EventArgs e)
        {
            if (_headerScrollViewer != null && _scrollDirection != 0)
            {
                _headerScrollViewer.ScrollToHorizontalOffset(_headerScrollViewer.HorizontalOffset + (_scrollDirection * 5));
            }
        }

        private class PopupController
        {
            private readonly Popup _popup;
            private readonly DispatcherTimer _openTimer;
            private readonly DispatcherTimer _closeTimer;
            private FrameworkElement? _pendingTarget;
            private Models.Stock? _pendingStock;

            public PopupController(Popup popup, int openDelayMs = 500)
            {
                _popup = popup;
                
                _openTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(openDelayMs) };
                _openTimer.Tick += OpenTimer_Tick;

                _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                _closeTimer.Tick += CloseTimer_Tick;
            }

            private void OpenTimer_Tick(object? sender, EventArgs e)
            {
                _openTimer.Stop();
                if (_pendingTarget != null && _pendingStock != null)
                {
                    _popup.DataContext = _pendingStock;
                    _popup.PlacementTarget = _pendingTarget;
                    _popup.IsOpen = true;
                }
            }

            private void CloseTimer_Tick(object? sender, EventArgs e)
            {
                // The anchor element (or its window) went away: close unconditionally.
                if (_popup.PlacementTarget is FrameworkElement anchor && !anchor.IsVisible)
                {
                    _popup.IsOpen = false;
                    _closeTimer.Stop();
                    return;
                }
                if (_popup.IsMouseOver) return;

                if (_popup.PlacementTarget is FrameworkElement target)
                {
                    var mousePos = Mouse.GetPosition(target);
                    if (mousePos.X >= 0 && mousePos.X <= target.ActualWidth &&
                        mousePos.Y >= 0 && mousePos.Y <= target.ActualHeight)
                    {
                        return;
                    }
                }

                _popup.IsOpen = false;
                _closeTimer.Stop();
            }

            public void OnMouseEnterTarget(FrameworkElement target, Models.Stock stock)
            {
                _closeTimer.Stop();

                if (_popup.IsOpen && _popup.DataContext == stock)
                {
                    return;
                }

                _pendingTarget = target;
                _pendingStock = stock;
                _openTimer.Start();
            }

            public void OnMouseLeaveTarget()
            {
                _openTimer.Stop();
                _closeTimer.Start();
            }

            public void OnMouseLeftButtonDownTarget(FrameworkElement target, Models.Stock stock)
            {
                _openTimer.Stop();
                _closeTimer.Stop();

                _popup.DataContext = stock;
                _popup.PlacementTarget = target;
                _popup.IsOpen = true;
            }

            public void OnMouseEnterPopup()
            {
                _closeTimer.Stop();
            }

            public void OnMouseLeavePopup()
            {
                _closeTimer.Start();
            }
        }

        private void ScrollLeftButton_Click(object sender, RoutedEventArgs e)
        {
            HandleScrollClick(sender, -1);
        }

        private void ScrollRightButton_Click(object sender, RoutedEventArgs e)
        {
            HandleScrollClick(sender, 1);
        }

        private void HandleScrollClick(object sender, int direction)
        {
            if (sender is RepeatButton btn && btn.TemplatedParent is TabControl tabControl)
            {
                var scrollViewer = tabControl.Template.FindName("HeaderScrollViewer", tabControl) as ScrollViewer;
                if (scrollViewer != null)
                {
                    var now = DateTime.Now;
                    var diff = (now - _lastScrollClickTime).TotalMilliseconds;
                    _lastScrollClickTime = now;

                    // If time since last click is large (initial click or delayed repeat), Snap.
                    // If small (interval repeat), Slide.
                    if (diff > 100)
                    {
                        SnapToTab(tabControl, scrollViewer, direction);
                    }
                    else
                    {
                        scrollViewer.ScrollToHorizontalOffset(scrollViewer.HorizontalOffset + (direction * 15));
                    }
                }
            }
        }

        private void SnapToTab(TabControl tabControl, ScrollViewer scrollViewer, int direction)
        {
            double currentOffset = scrollViewer.HorizontalOffset;
            double targetOffset = currentOffset;
            double minDistance = double.MaxValue;

            foreach (var item in tabControl.Items)
            {
                if (tabControl.ItemContainerGenerator.ContainerFromItem(item) is TabItem tabItem)
                {
                    // Calculate absolute position of the tab
                    var transform = tabItem.TransformToAncestor(scrollViewer);
                    var pos = transform.Transform(new Point(0, 0));
                    double absoluteX = pos.X + currentOffset;

                    if (direction > 0) // Right
                    {
                        // Find closest tab starting to the right of current offset
                        if (absoluteX > currentOffset + 5)
                        {
                            double dist = absoluteX - currentOffset;
                            if (dist < minDistance)
                            {
                                minDistance = dist;
                                targetOffset = absoluteX;
                            }
                        }
                    }
                    else // Left
                    {
                        // Find closest tab starting to the left of current offset
                        if (absoluteX < currentOffset - 5)
                        {
                            double dist = currentOffset - absoluteX;
                            if (dist < minDistance)
                            {
                                minDistance = dist;
                                targetOffset = absoluteX;
                            }
                        }
                    }
                }
            }

            if (minDistance != double.MaxValue)
            {
                scrollViewer.ScrollToHorizontalOffset(targetOffset);
            }
        }

        private void HeaderScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (sender is ScrollViewer sv && sv.TemplatedParent is TabControl tabControl)
            {
                var leftBtn = tabControl.Template.FindName("ScrollLeftButton", tabControl) as RepeatButton;
                var rightBtn = tabControl.Template.FindName("ScrollRightButton", tabControl) as RepeatButton;

                if (leftBtn != null)
                {
                    leftBtn.Visibility = sv.HorizontalOffset > 0.5 ? Visibility.Visible : Visibility.Collapsed;
                }

                if (rightBtn != null)
                {
                    rightBtn.Visibility = sv.HorizontalOffset < (sv.ScrollableWidth - 0.5) ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }

        private void StockItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _startPoint = e.GetPosition(null);
        }

        private void StockItem_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed && sender is ListViewItem listViewItem)
            {
                Point position = e.GetPosition(null);
                if (Math.Abs(position.X - _startPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||
                    Math.Abs(position.Y - _startPoint.Y) > SystemParameters.MinimumVerticalDragDistance)
                {
                    if (listViewItem.DataContext is Models.Stock stock)
                    {
                        // Create Adorner
                        var adornerLayer = AdornerLayer.GetAdornerLayer(listViewItem);
                        if (adornerLayer != null)
                        {
                            _stockDragAdorner = new Helpers.DragAdorner(listViewItem, listViewItem, 0.7);
                            adornerLayer.Add(_stockDragAdorner);
                        }

                        try
                        {
                            DragDrop.DoDragDrop(listViewItem, stock, DragDropEffects.Move);
                        }
                        finally
                        {
                            // Cleanup Adorner
                            if (_stockDragAdorner != null)
                            {
                                adornerLayer?.Remove(_stockDragAdorner);
                                _stockDragAdorner = null;
                            }
                        }
                        e.Handled = true;
                    }
                }
            }
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (_stockDragAdorner != null)
            {
                Point position = e.GetPosition(this);
                // We need to calculate offset relative to where the drag started, 
                // but since we don't have the original element position easily accessible here without more state,
                // we'll just position it at the mouse cursor for now.
                // Ideally DragAdorner.UpdatePosition takes an offset.
                // Let's assume UpdatePosition expects translation from original position.
                
                // Actually, DragAdorner usually updates RenderTransform.
                // If we want it to follow the mouse, we need to know the initial mouse position relative to the element.
                // But for simplicity, let's just try to update it based on current mouse position relative to start point.
                
                // _startPoint is captured in StockItem_PreviewMouseLeftButtonDown (Window coordinates)
                // position is current Window coordinates.
                
                double offsetX = position.X - _startPoint.X;
                double offsetY = position.Y - _startPoint.Y;
                
                _stockDragAdorner.UpdatePosition(offsetX, offsetY);
            }
        }

        private void ScrollLeftButton_DragOver(object sender, DragEventArgs e)
        {
            if (_headerScrollViewer != null)
            {
                _headerScrollViewer.ScrollToHorizontalOffset(_headerScrollViewer.HorizontalOffset - 5);
            }
        }

        private void ScrollRightButton_DragOver(object sender, DragEventArgs e)
        {
            if (_headerScrollViewer != null)
            {
                _headerScrollViewer.ScrollToHorizontalOffset(_headerScrollViewer.HorizontalOffset + 5);
            }
        }

        private void TabItem_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(typeof(Models.Stock)) &&
                sender is System.Windows.Controls.TabItem tabItem &&
                tabItem.DataContext is ViewModels.PortfolioTabViewModel targetTab &&
                !targetTab.IsAddButton)
            {
                e.Effects = DragDropEffects.Move;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void TabItem_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(typeof(Models.Stock)) &&
                sender is System.Windows.Controls.TabItem tabItem &&
                tabItem.DataContext is ViewModels.PortfolioTabViewModel targetTab &&
                !targetTab.IsAddButton)
            {
                var stock = e.Data.GetData(typeof(Models.Stock)) as Models.Stock;
                if (stock != null && DataContext is ViewModels.MainViewModel vm)
                {
                    vm.MoveStockToTab(stock, targetTab);
                }
            }
            e.Handled = true;
        }
    }
}
