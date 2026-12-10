using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenReo.Core.Diagnostics;
using OpenReo.Core.Localization;
using OpenReo.Core.Models;
using OpenReo.Core.Reolink;

namespace OpenReo.App.CameraSettings;

/// <summary>
/// Copies selected settings sections of one camera to other cameras of the same model/firmware.
/// For every target the sections are read first, the copyable values are taken over (names,
/// clock and passwords that were not newly entered stay as they are) and only the differences
/// are sent – exactly like "Übernehmen" in the settings window.
/// </summary>
public partial class CopySettingsDialog : Window
{
    private sealed record SectionItem(int Index, SettingsSection Section, CheckBox Check);
    private sealed record CameraItem(CameraConfig Camera, CheckBox Check, TextBlock Status);

    private readonly CameraConfig _source;
    private readonly List<SectionItem> _sections = new();
    private readonly List<CameraItem> _cameras = new();
    private readonly string? _model;
    private readonly string? _firmware;
    private bool _running;
    private bool _cancel;

    /// <summary>Ask before overwriting the target cameras (switched off by automated tests).</summary>
    public bool Confirm { get; init; } = true;

    public CopySettingsDialog(CameraConfig source, IReadOnlyList<SettingsPage> pages, IEnumerable<CameraConfig> targets)
    {
        InitializeComponent();
        _source = source;
        Title = Lang.F("Einstellungen von „{0}“ übertragen", source.Name);

        var all = pages.SelectMany(p => p.Sections).ToList();
        var devInfo = all.FirstOrDefault(s => s.GetCmd == "GetDevInfo" && s.Supported);
        _model = JsonUtil.AsString(JsonUtil.Get(devInfo?.Edited, "DevInfo.model"));
        _firmware = JsonUtil.AsString(JsonUtil.Get(devInfo?.Edited, "DevInfo.firmVer"));

        bool anyDirty = all.Any(s => s.IsDirty);
        IntroText.Text = Lang.T("Die gewählten Bereiche werden mit den hier angezeigten Werten auf die gewählten Kameras geschrieben. ") +
                         Lang.T("Kamera- und Kanalnamen, die Uhrzeit sowie nicht neu eingegebene Passwörter bleiben auf jeder Kamera unverändert.") +
                         (anyDirty ? Lang.T(" Noch nicht übernommene Änderungen werden mit übertragen – für diese Kamera selbst bitte zusätzlich „Übernehmen“ klicken.") : "") +
                         (_model != null ? "\n" + Lang.F("Quelle: {0} · Firmware {1}", _model, _firmware ?? "?") : "");

        foreach (var page in pages)
        {
            foreach (var s in page.Sections)
            {
                int index = all.IndexOf(s);
                if (!s.CanCopy) continue;
                var label = new TextBlock { Text = $"{Lang.T(page.Title)} › {Lang.T(s.Title)}" };
                if (s.HasCopyableChanges) label.Inlines.Add(new System.Windows.Documents.Run("  " + Lang.T("(geändert)")) { Foreground = (Brush)FindResource("WarnBrush") });
                var cb = new CheckBox { Content = label, IsChecked = s.HasCopyableChanges, Margin = new Thickness(0, 4, 0, 4) };
                cb.Click += (_, _) => UpdateButtons();
                _sections.Add(new SectionItem(index, s, cb));
                SectionPanel.Children.Add(cb);
            }
        }

        foreach (var cam in targets.Where(c => c.Id != source.Id))
        {
            var info = cam.Channel > 1 ? Lang.F("{0} · Kanal {1}", cam.Host, cam.Channel) : cam.Host;
            if (!string.IsNullOrWhiteSpace(cam.Model)) info += " · " + cam.Model;
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = cam.Name });
            text.Children.Add(new TextBlock { Text = info, Style = (Style)FindResource("DimText"), FontSize = 11.5 });
            var cb = new CheckBox { Content = text, VerticalAlignment = VerticalAlignment.Center };
            cb.Click += (_, _) => UpdateButtons();
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), FontSize = 11.5 };
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(status, 1);
            row.Children.Add(cb);
            row.Children.Add(status);
            _cameras.Add(new CameraItem(cam, cb, status));
            CameraPanel.Children.Add(row);
        }
        NoCamerasText.Visibility = _cameras.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_sections.Count == 0)
            SectionPanel.Children.Add(new TextBlock { Text = Lang.T("Diese Kamera hat keine übertragbaren Einstellungen."), Style = (Style)FindResource("DimText") });

        Closing += (_, e) =>
        {
            if (!_running) return;
            e.Cancel = true;
            _cancel = true;
            StatusText.Text = Lang.T("Wird nach der aktuellen Kamera abgebrochen …");
        };
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Close(); } };
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        TransferButton.IsEnabled = !_running && _sections.Any(s => s.Check.IsChecked == true) && _cameras.Any(c => c.Check.IsChecked == true);
        CloseButton.Content = _running ? Lang.T("Abbrechen") : Lang.T("Schließen");
        foreach (var c in _sections) c.Check.IsEnabled = !_running;
        foreach (var c in _cameras) c.Check.IsEnabled = !_running;
        StrictCheck.IsEnabled = !_running;
    }

    private void SetAll(IEnumerable<CheckBox> boxes, bool value)
    {
        if (_running) return;
        foreach (var b in boxes) b.IsChecked = value;
        UpdateButtons();
    }

    private void OnSectionsAll(object sender, RoutedEventArgs e) => SetAll(_sections.Select(s => s.Check), true);
    private void OnSectionsNone(object sender, RoutedEventArgs e) => SetAll(_sections.Select(s => s.Check), false);
    private void OnCamerasAll(object sender, RoutedEventArgs e) => SetAll(_cameras.Select(c => c.Check), true);
    private void OnCamerasNone(object sender, RoutedEventArgs e) => SetAll(_cameras.Select(c => c.Check), false);
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void Show(CameraItem item, string text, string brush)
    {
        item.Status.Text = text;
        item.Status.Foreground = (Brush)FindResource(brush);
    }

    private async void OnTransferClick(object sender, RoutedEventArgs e)
    {
        var sections = _sections.Where(s => s.Check.IsChecked == true).ToList();
        var targets = _cameras.Where(c => c.Check.IsChecked == true).ToList();
        if (sections.Count == 0 || targets.Count == 0 || _running) return;
        if (Confirm && MessageBox.Show(this, Lang.F("{0} Bereich(e) auf {1} Kamera(s) übertragen? Die bisherigen Werte dieser Kameras werden überschrieben.", sections.Count, targets.Count),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _running = true;
        _cancel = false;
        UpdateButtons();
        Cursor = System.Windows.Input.Cursors.AppStarting;
        foreach (var t in _cameras) t.Status.Text = "";
        int done = 0, failed = 0;
        try
        {
            foreach (var target in targets)
            {
                if (_cancel)
                {
                    Show(target, Lang.T("Abgebrochen"), "TextDimBrush");
                    continue;
                }
                StatusText.Text = Lang.F("Übertrage auf {0} …", target.Camera.Name);
                bool ok = await TransferAsync(target, sections, StrictCheck.IsChecked == true);
                if (ok) done++; else failed++;
            }
        }
        finally
        {
            _running = false;
            Cursor = null;
            UpdateButtons();
        }
        StatusText.Text = _cancel ? Lang.T("Abgebrochen.") : Lang.F("Fertig: {0} Kamera(s) erfolgreich, {1} mit Problemen.", done, failed);
    }

    /// <summary>Transfers the sections to one camera; returns false on any error or when skipped.</summary>
    private async Task<bool> TransferAsync(CameraItem target, List<SectionItem> sections, bool strict)
    {
        var cam = target.Camera;
        Show(target, Lang.T("Verbinde …"), "TextDimBrush");
        try
        {
            await using var session = await ReolinkSession.ConnectAsync(cam.Host, cam.HttpPort, cam.Username, cam.Password, CancellationToken.None);
            var all = SettingsCatalog.Create(Math.Max(0, cam.Channel - 1)).SelectMany(p => p.Sections).ToList();

            if (strict)
            {
                var devInfo = all.First(s => s.GetCmd == "GetDevInfo");
                await devInfo.LoadAsync(session, cam.Host);
                var model = JsonUtil.AsString(JsonUtil.Get(devInfo.Edited, "DevInfo.model"));
                var firmware = JsonUtil.AsString(JsonUtil.Get(devInfo.Edited, "DevInfo.firmVer"));
                if (_model == null || model == null)
                {
                    Show(target, Lang.T("Übersprungen: Modell/Firmware nicht lesbar"), "WarnBrush");
                    return false;
                }
                if (model != _model || firmware != _firmware)
                {
                    Show(target, Lang.F("Übersprungen: {0} · Firmware {1}", model, firmware ?? "?"), "WarnBrush");
                    return false;
                }
            }

            int changed = 0, same = 0;
            var errors = new List<string>();
            foreach (var item in sections)
            {
                var src = item.Section;
                var dst = all[item.Index];
                Show(target, Lang.F("Lese {0} …", Lang.T(src.Title)), "TextDimBrush");
                await dst.LoadAsync(session, cam.Host);
                if (!dst.Supported || dst.ActiveSetCmd == null)
                {
                    errors.Add(Lang.F("{0}: von dieser Kamera nicht unterstützt", Lang.T(src.Title)));
                    continue;
                }
                dst.CopyValuesFrom(src);
                var param = dst.BuildSetParam();
                if (param == null)
                {
                    same++;
                    continue;
                }
                Show(target, Lang.F("Speichere {0} …", Lang.T(src.Title)), "TextDimBrush");
                var r = await session.ExecuteAsync(dst.ActiveSetCmd, param);
                if (r.Ok) changed++;
                else
                {
                    errors.Add($"{Lang.T(src.Title)}: {r.ErrorDetail ?? Lang.T("Fehler")}");
                    Log.Warn($"Copy settings to {cam.Host}: {dst.ActiveSetCmd} failed: {r.ErrorDetail} ({r.RspCode})");
                }
            }

            Log.Info($"Camera settings copied from {_source.Host} to {cam.Host}: {changed} changed, {same} unchanged, {errors.Count} failed");
            if (errors.Count > 0)
            {
                Show(target, Lang.F("{0} übertragen, Fehler: {1}", changed, string.Join("; ", errors)), "ErrorBrush");
                return false;
            }
            Show(target, changed > 0 ? Lang.F("✓ {0} Bereich(e) übertragen", changed) : Lang.T("✓ Bereits identisch"), "OkBrush");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Copy settings to {cam.Host}: {ex.Message}");
            Show(target, Lang.T("Fehler: ") + ex.Message, "ErrorBrush");
            return false;
        }
    }
}
