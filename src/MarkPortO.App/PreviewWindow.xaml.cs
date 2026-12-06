// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 umineko73
//
// This file is part of MarkPortO.
//
// MarkPortO is free software: you can redistribute it and/or modify it under the terms of
// the GNU General Public License, version 3 only, as published by the Free Software Foundation.
//
// MarkPortO is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY;
// without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See the GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License along with MarkPortO.
// If not, see <https://www.gnu.org/licenses/gpl-3.0.html>.

using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MarkPortO.App.Services;
using MarkPortO.App.ViewModels;
using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Markdown;

namespace MarkPortO.App;

/// <summary>
/// The preview of a converted file (FR-068): the pages on the left, the image of the page above and its Markdown below.
/// While the file is being converted it follows the work: the list is read again when the file changes, and the page that is
/// being read is selected as long as "follow" is checked.
/// </summary>
public partial class PreviewWindow : Window
{
    private FileItemViewModel _item;
    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly List<PreviewItem> _items = [];
    private bool _selectingByProgram;
    private int _version;
    private int? _requestedPage;

    internal void GoToPage(int index)
    {
        FollowBox.IsChecked = false;
        _requestedPage = index;
        if (IsLoaded)
        {
            _ = ReloadAsync();
        }
    }

    /// <summary>The window went to another file (FR-137): the file it showed, the file it shows now.</summary>
    public event Action<FileItemViewModel, FileItemViewModel>? ItemSwitched;

    public PreviewWindow(FileItemViewModel item, MainViewModel viewModel)
    {
        InitializeComponent();

        // The first size is larger than the screen of a small display allows: it stays inside the work area.
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        _item = item;
        _viewModel = viewModel;
        Title = UiText.Get("Preview_Title", item.FileName);
        PageList.ItemsSource = _items;
        RightDragScroll.Attach(ImageScroll);

        // The pages are read again, at most every half second, when the file changes while it is converted.
        _refresh.Tick += async (_, _) =>
        {
            _refresh.Stop();
            await ReloadAsync();
        };
        _item.PropertyChanged += OnItemChanged;
        _viewModel.PropertyChanged += OnViewModelChanged;
        _viewModel.Files.CollectionChanged += OnFilesChanged;
        Closed += (_, _) =>
        {
            _item.PropertyChanged -= OnItemChanged;
            _viewModel.PropertyChanged -= OnViewModelChanged;
            _viewModel.Files.CollectionChanged -= OnFilesChanged;
            _refresh.Stop();
            TextPane.Release();
            VlmPane.Release();
        };

        TextPane.PageStepRequested += Step;
        VlmPane.PageStepRequested += Step;
        TextPane.Header = UiText.Get("Preview_PaneText");
        VlmPane.Header = UiText.Get("Preview_PaneVlm");
        ShowVlmBox.IsChecked = _item.Source is { Step3: not StepStatus.NotApplicable };
        FollowBox.IsChecked = _item.Source is { Step3: StepStatus.Running or StepStatus.Pending };
        Loaded += async (_, _) =>
        {
            await Task.WhenAll(TextPane.InitialiseAsync(), VlmPane.InitialiseAsync());
            if (TextPane.WebFailed)
            {
                TextRadio.IsChecked = true;
                RenderedRadio.IsEnabled = false;
            }

            Arrange();
            UpdateControls();
            await ReloadAsync();
        };
    }

    // ---- the other files of the list (FR-137) ----

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.BeginInvoke(UpdateControls);

    private void OnFilesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        => Dispatcher.BeginInvoke(UpdateControls);

    /// <summary>The files that the window can go through: the files of the list that have pages, in the order of the list.</summary>
    private List<FileItemViewModel> Neighbours() => [.. _viewModel.Files.Where(f => f.CanPreview || ReferenceEquals(f, _item))];

    private void UpdateControls()
    {
        var files = Neighbours();
        var index = files.IndexOf(_item);
        PrevFileButton.IsEnabled = index > 0;
        NextFileButton.IsEnabled = index >= 0 && index < files.Count - 1;
        Title = index >= 0 && files.Count > 1 ? UiText.Get("Preview_TitleOf", _item.FileName, index + 1, files.Count)
            : UiText.Get("Preview_Title", _item.FileName);

        var document = _item.Source;
        var canEdit = !_viewModel.IsRunning && document is not null && _viewModel.Step3 && _viewModel.Files.Contains(_item);
        // a past output that is not in the list has no marks
        MarkPageButton.IsEnabled = canEdit && PageList.SelectedItem is PreviewItem { CanMark: true };
        MarkFailedButton.IsEnabled = canEdit && document!.Pages.Any(p => p.ReadsInStep3 && p.Step3 == PageStep3Status.Failed);
    }

    private void OnPrevFile(object sender, RoutedEventArgs e) => SwitchFile(-1);

    private void OnNextFile(object sender, RoutedEventArgs e) => SwitchFile(1);

    /// <summary>Shows the file before or after this one. The settings of the window stay; the first page is shown.</summary>
    private void SwitchFile(int delta)
    {
        var files = Neighbours();
        var index = files.IndexOf(_item) + delta;
        if (index < 0 || index >= files.Count || files.IndexOf(_item) < 0)
        {
            return;
        }

        var next = files[index];
        var previous = _item;
        _item.PropertyChanged -= OnItemChanged;
        _requestedPage = null;
        _item = next;
        _item.PropertyChanged += OnItemChanged;
        _version++;
        _items.Clear();
        PageList.Items.Refresh();
        PageList.SelectedItem = null;
        ReviewList.ItemsSource = null; // the buttons of the earlier file must not move this file to a page
        ReviewExpander.Header = string.Empty;
        ShowVlmBox.IsChecked = _item.Source is { Step3: not StepStatus.NotApplicable };
        FollowBox.IsChecked = _item.Source is { Step3: StepStatus.Running or StepStatus.Pending };
        _viewModel.Selected = next;
        ItemSwitched?.Invoke(previous, next);
        Arrange();
        UpdateControls();
        _ = ReloadAsync();
    }

    // ---- the pages to read again with the VLM (FR-138, FR-139) ----

    private void OnPageMarkClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // the state of the box comes from the page, not from the click
        if (sender is System.Windows.Controls.CheckBox { DataContext: PreviewItem item })
        {
            ToggleMark(item);
        }
    }

    private void OnMarkPage(object sender, RoutedEventArgs e)
    {
        if (PageList.SelectedItem is PreviewItem item)
        {
            ToggleMark(item);
        }
    }

    private void ToggleMark(PreviewItem item)
    {
        if (!item.CanMark || _item.Source is not { } document || !_viewModel.SetRereadMarks(document, [item.Page.Index], !item.Marked))
        {
            return;
        }

        var index = _items.IndexOf(item);
        if (index >= 0)
        {
            _items[index].Update(item.Page with { RereadMark = !item.Marked }, document.Step3 != StepStatus.NotApplicable);
            PageList.Items.Refresh();
        }

        UpdateControls();
    }

    private async void OnMarkFailed(object sender, RoutedEventArgs e)
    {
        if (_item.Source is { } document && _viewModel.MarkFailedForReread(document))
        {
            await ReloadAsync();
            UpdateControls();
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_refresh.IsEnabled)
        {
            _refresh.Start();
        }
    }

    private async Task ReloadAsync()
    {
        if (_item.Source is not { } document)
        {
            return;
        }

        var version = ++_version;
        var pages = await Task.Run(() => PagePreview.Load(document));
        if (version != _version)
        {
            return;
        }

        var selected = (PageList.SelectedItem as PreviewItem)?.Page.Index;
        var vlmOn = document.Step3 != StepStatus.NotApplicable;
        if (!ReferenceEquals(ReviewList.ItemsSource, _item.ReviewIssues))
        {
            ReviewList.ItemsSource = _item.ReviewIssues; // only when the content changed: the list keeps its scroll position
        }

        ReviewExpander.Header = _item.ReviewSummary;
        UpdateControls();
        for (var i = 0; i < pages.Count; i++)
        {
            if (i < _items.Count)
            {
                _items[i].Update(pages[i], vlmOn);
            }
            else
            {
                _items.Add(new PreviewItem(pages[i], vlmOn));
            }
        }

        while (_items.Count > pages.Count)
        {
            _items.RemoveAt(_items.Count - 1);
        }

        PageList.Items.Refresh();

        // Follow the work: the latest page that is finished (read, or failed) when the VLM is used; the last page otherwise.
        // Without a finished page yet, the choice stays as it is.
        var target = _requestedPage ?? selected;
        _requestedPage = null;
        if (FollowBox.IsChecked == true && pages.Count > 0)
        {
            var finished = vlmOn ? pages.LastOrDefault(p => !p.IsDeleted && p.Step3 is PageStep3Status.Done or PageStep3Status.Failed)
                : pages[^1];
            target = finished?.Index ?? target;
        }

        target ??= pages.FirstOrDefault()?.Index;
        var item = _items.FirstOrDefault(p => p.Page.Index == target);
        if (item is not null && !ReferenceEquals(item, PageList.SelectedItem))
        {
            _selectingByProgram = true;
            PageList.SelectedItem = item;
            PageList.ScrollIntoView(item);
            _selectingByProgram = false;
        }

        // The selected page may have new content (its VLM result, its image).
        await ShowAsync();
    }

    private void OnPageChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateControls();
        // A page that the user chooses stops the following; the program's own choice does not.
        if (!_selectingByProgram && IsLoaded)
        {
            FollowBox.IsChecked = false;
        }

        _ = ShowAsync();
    }

    private void OnReviewPage(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ReviewIssueItem { PageIndex: int page } })
        {
            GoToPage(page);
        }
    }

    private async Task ShowAsync()
    {
        if (PageList.SelectedItem is not PreviewItem item)
        {
            ImageHeader.Text = UiText.Get("Preview_PaneImage");
            PageImage.Source = null;
            NoImageText.Visibility = Visibility.Visible;
            TextPane.Show(string.Empty, string.Empty, false);
            VlmPane.Show(string.Empty, string.Empty, false);
            return;
        }

        var page = item.Page;
        ShowImage(page.ImagePath);
        ImageHeader.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.Get("Preview_PaneImageAt"), page.Index, PageList.Items.Count);

        var folder = _item.Source?.OutputFolder ?? string.Empty;
        var rendered = RenderedRadio.IsChecked == true;
        var text = PagePreview.WithoutVlm(page.Markdown);
        var key = $"{_item.Source?.DocId}:{page.Index}";
        // The Markdown of an extractor is the same for every page: its key has no page, so that it stays where it is when the page changes
        // (FR-114).
        var textKey = _item.Source?.Extractor is null ? key : $"{_item.Source.DocId}:whole";
        TextPane.Show(text.Length > 0 ? text : UiText.Get("Preview_NoMarkdown"), folder, rendered, textKey);
        var vlm = page.Vlm ?? (page.Step3 == PageStep3Status.Failed ? UiText.Get("Preview_VlmFailed") : UiText.Get("Preview_NoVlm"));
        VlmPane.Show(vlm, folder, rendered, key);
        await Task.CompletedTask;
    }

    /// <summary>
    /// Places the chosen panes in the grid, side by side or stacked. The panes stay in the grid (a WebView2 does not like to be moved);
    /// the chosen ones take slots 0, 2, 4 and the splitters between them slots 1 and 3; the other slots have no size.
    /// </summary>
    private void Arrange()
    {
        var sideBySide = SideBySideRadio.IsChecked == true;
        var chosen = new List<FrameworkElement>();
        if (ShowImageBox.IsChecked == true) { chosen.Add(ImagePane); }
        if (ShowTextBox.IsChecked == true) { chosen.Add(TextPane); }
        if (ShowVlmBox.IsChecked == true) { chosen.Add(VlmPane); }

        PaneGrid.ColumnDefinitions.Clear();
        PaneGrid.RowDefinitions.Clear();
        for (var slot = 0; slot < 5; slot++)
        {
            var isPane = slot % 2 == 0;
            var used = isPane ? slot / 2 < chosen.Count : slot / 2 < chosen.Count - 1;
            var length = !used ? new GridLength(0) : isPane ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            if (sideBySide)
            {
                PaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = length, MinWidth = used && isPane ? 80 : 0 });
            }
            else
            {
                PaneGrid.RowDefinitions.Add(new RowDefinition { Height = length, MinHeight = used && isPane ? 60 : 0 });
            }
        }

        FrameworkElement[] all = [ImagePane, TextPane, VlmPane];
        foreach (var pane in all)
        {
            pane.Visibility = chosen.Contains(pane) ? Visibility.Visible : Visibility.Collapsed;
        }

        for (var k = 0; k < chosen.Count; k++)
        {
            Place(chosen[k], k * 2, sideBySide);
        }

        GridSplitter[] splitters = [Split0, Split1];
        for (var k = 0; k < splitters.Length; k++)
        {
            var splitter = splitters[k];
            splitter.Visibility = k < chosen.Count - 1 ? Visibility.Visible : Visibility.Collapsed;
            Place(splitter, k * 2 + 1, sideBySide);
            splitter.ResizeDirection = sideBySide ? GridResizeDirection.Columns : GridResizeDirection.Rows;
            splitter.Width = sideBySide ? 6 : double.NaN;
            splitter.Height = sideBySide ? double.NaN : 6;
            splitter.HorizontalAlignment = sideBySide ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            splitter.VerticalAlignment = sideBySide ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        }
    }

    private static void Place(UIElement element, int slot, bool sideBySide)
    {
        Grid.SetColumn(element, sideBySide ? slot : 0);
        Grid.SetRow(element, sideBySide ? 0 : slot);
    }

    private void OnLayoutChanged(object sender, RoutedEventArgs e)
    {
        // The events also come while the window is being made from the XAML, before every control exists.
        if (IsLoaded)
        {
            Arrange();
        }
    }

    private string? _shownImage;
    private DateTime _shownImageStamp;

    private void ShowImage(string? path)
    {
        if (path is null)
        {
            _shownImage = null;
            PageImage.Source = null;
            NoImageText.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            // The same file, not written again: leave the picture (and its scroll position) as it is.
            var stamp = File.GetLastWriteTimeUtc(path);
            if (path == _shownImage && stamp == _shownImageStamp && PageImage.Source is not null)
            {
                return;
            }

            _shownImage = path;
            _shownImageStamp = stamp;
            // Read the file at once, so that it is not locked (the conversion may write it again).
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            PageImage.Source = image;
            NoImageText.Visibility = Visibility.Collapsed;
            ApplyImageSize();
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException or UriFormatException)
        {
            PageImage.Source = null;
            NoImageText.Visibility = Visibility.Visible;
        }
    }

    private void OnViewChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            _ = ShowAsync();
        }
    }

    // The zoom of the image (FR-109): 1 is the size that fits the pane. The wheel
    // with Ctrl (the pointer stays on the same point of the image), Ctrl and plus or minus zoom; Ctrl and 0 is 100% again.
    private const double MinimumZoom = 0.1;
    private const double MaximumZoom = 8.0;
    private double _imageZoom = 1.0;

    private void ApplyImageSize()
    {
        if (ImageScroll is null || PageImage is null)
        {
            return;
        }

        if (_imageZoom == 1.0)
        {
            // As it was: the image fills the pane and follows its size.
            PageImage.Stretch = System.Windows.Media.Stretch.Uniform;
            PageImage.Width = double.NaN;
            PageImage.Height = double.NaN;
            ImageScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            ImageScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            return;
        }

        ImageScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        ImageScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        if (PageImage.Source is not System.Windows.Media.Imaging.BitmapSource source || source.DpiX <= 0 || source.DpiY <= 0)
        {
            PageImage.Stretch = System.Windows.Media.Stretch.None;
            return;
        }

        var width = source.PixelWidth * 96.0 / source.DpiX;
        var height = source.PixelHeight * 96.0 / source.DpiY;
        var scale = _imageZoom;
        if (ImageScroll.ActualWidth > 0 && ImageScroll.ActualHeight > 0)
        {
            scale *= Math.Min(ImageScroll.ActualWidth / width, ImageScroll.ActualHeight / height);
        }

        PageImage.Stretch = System.Windows.Media.Stretch.Fill;
        PageImage.Width = Math.Max(1.0, width * scale);
        PageImage.Height = Math.Max(1.0, height * scale);
    }

    private void OnImageScrollSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_imageZoom != 1.0)
        {
            ApplyImageSize();
        }
    }

    private void ZoomImage(double factor, Point? anchorInViewer)
    {
        var zoom = Math.Clamp(Math.Round(_imageZoom * factor, 3), MinimumZoom, MaximumZoom);
        if (zoom == _imageZoom)
        {
            return;
        }

        // The point of the image under the pointer (as a fraction of the image) stays under it.
        var before = anchorInViewer is { } anchor && PageImage.ActualWidth > 0 && PageImage.ActualHeight > 0
            ? (X: (ImageScroll.HorizontalOffset + anchor.X - Math.Max(0, (ImageScroll.ViewportWidth - PageImage.ActualWidth) / 2))
                / PageImage.ActualWidth,
               Y: (ImageScroll.VerticalOffset + anchor.Y) / PageImage.ActualHeight)
            : ((double X, double Y)?)null;
        _imageZoom = zoom;
        ApplyImageSize();
        if (before is { } fraction && anchorInViewer is { } at)
        {
            ImageScroll.UpdateLayout();
            ImageScroll.ScrollToHorizontalOffset((fraction.X * PageImage.ActualWidth) - at.X + Math.Max(0,
                (ImageScroll.ViewportWidth - PageImage.ActualWidth) / 2));
            ImageScroll.ScrollToVerticalOffset((fraction.Y * PageImage.ActualHeight) - at.Y);
        }
    }

    private async void OnRefresh(object sender, RoutedEventArgs e) => await ReloadAsync();

    // The left and right arrow keys, and the wheel at the end of what a pane can scroll, go to the page before or after.

    private void Step(int delta)
    {
        var index = Math.Clamp(PageList.SelectedIndex + delta, 0, Math.Max(0, _items.Count - 1));
        if (_items.Count == 0 || index == PageList.SelectedIndex)
        {
            return;
        }

        PageList.SelectedIndex = index;
        PageList.ScrollIntoView(PageList.SelectedItem);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && ImagePane.IsVisible && ImageScroll.IsMouseOver)
        {
            switch (e.Key)
            {
                case Key.D0 or Key.NumPad0:
                    ZoomImage(1.0 / _imageZoom, null);
                    e.Handled = true;
                    return;
                case Key.OemPlus or Key.Add:
                    ZoomImage(1.1, null);
                    e.Handled = true;
                    return;
                case Key.OemMinus or Key.Subtract:
                    ZoomImage(1.0 / 1.1, null);
                    e.Handled = true;
                    return;
            }
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Left or Key.Right)
        {
            SwitchFile(e.Key == Key.Right ? 1 : -1); // FR-137
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Left or Key.Right))
        {
            return;
        }

        Step(e.Key == Key.Right ? 1 : -1);
        e.Handled = true;
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Delta != 0 && ImagePane.IsVisible && ImageScroll.IsMouseOver)
        {
            ZoomImage(Math.Pow(1.1, e.Delta / 120.0), e.GetPosition(ImageScroll));
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.None || e.Delta == 0)
        {
            return;
        }

        var down = e.Delta < 0;
        var scroller = ScrollerOf(e.OriginalSource as DependencyObject);
        var canScroll = scroller is not null && (down ? scroller.VerticalOffset < scroller.ScrollableHeight - 0.5
            : scroller.VerticalOffset > 0.5);
        if (canScroll)
        {
            WheelGesture.Scrolled();
            return; // the pane scrolls as it does
        }

        // At the end (or where nothing scrolls) the pane stops there. The page changes only for a wheel that starts after a pause,
        // so a scroll that goes on past the end does not carry on to the next page (FR-080).
        e.Handled = true;
        var fits = scroller is null || scroller.ScrollableHeight <= 0.5;
        if (fits ? WheelGesture.StepsWhenFits() : WheelGesture.StartsAtEnd())
        {
            Step(down ? 1 : -1);
        }
    }

    private static ScrollViewer? ScrollerOf(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is ScrollViewer viewer)
            {
                return viewer;
            }

            element = element is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }

        return null;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }

    /// <summary>One line of the list of pages.</summary>
    private sealed class PreviewItem(PreviewPage page, bool vlmOn)
    {
        public PreviewPage Page { get; private set; } = page;

        public string Title { get; private set; } = TitleOf(page, vlmOn);

        /// <summary>The page is marked to be read again (FR-138).</summary>
        public bool Marked { get; private set; } = page.RereadMark;

        /// <summary>A mark can be put on the page: the VLM reads it.</summary>
        public bool CanMark { get; private set; } = page.CanReread && vlmOn;

        public void Update(PreviewPage next, bool vlmOnNow)
        {
            Page = next;
            Title = TitleOf(next, vlmOnNow);
            Marked = next.RereadMark;
            CanMark = next.CanReread && vlmOnNow;
        }

        private static string TitleOf(PreviewPage page, bool vlmOn)
        {
            var mark = page.IsDeleted ? "  ×"
                : !vlmOn ? string.Empty
                : page.IsOutOfRange ? "  –"
                : page.Step3 switch
                {
                    PageStep3Status.Done => "  ✓",
                    PageStep3Status.Failed => "  !",
                    PageStep3Status.Running => "  ▶",
                    _ => "  …",
                };
            return $"{page.Index}  "
                + $"{MarkPortO.Core.Localization.PageLabel.Text(page.Label, System.Globalization.CultureInfo.CurrentUICulture)}{mark}";
        }
    }
}
