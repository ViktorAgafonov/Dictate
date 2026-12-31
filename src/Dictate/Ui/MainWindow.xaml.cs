using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Dictate.Asr;
using Dictate.Diagnostics;
using Dictate.Dictation;

namespace Dictate.Ui;

/// <summary>
/// Main window: mic selection/config + test, model/device/language, start/stop,
/// phrase log, autostart/hold options. Closing the window hides the app to the
/// tray; the tray menu (show/autostart/hold/exit) is managed by DictationTray.
/// </summary>
public partial class MainWindow : Window
{
    private static readonly string[] Models =
        { GigaAmV4Int8Model.Id, TinyAsrModel.Id };
    private static readonly string[] Languages = { "auto", "ru", "en", "uk", "be", "de", "fr", "es", "zh", "ja" };

    private readonly AppSettings _settings;
    private readonly DictationEngine _engine;
    private readonly DictationTray _tray;
    private readonly HotkeyWindow _hotkeyWindow;
    private readonly HotkeyManager _hotkeys;

    private bool _loadingUi;
    private bool _exiting;
    private bool _dictationHasInsertedText;
    private string _lastInserted = string.Empty;
    private string _livePhraseText = string.Empty;
    private string _lastPhrase = string.Empty;
    private bool _lastPhraseSaved;
    private float _levelEnv; // smoothed envelope for the mic level meter (VU-like attack/release)

    public MainWindow(bool startHidden)
    {
        InitializeComponent();
        Icon = AppIcon.CreateImageSource(); // title bar / taskbar icon, same design as the tray
        _ = startHidden; // visibility is controlled by Program (app.Run without window)

        _settings = AppSettings.Load();
        Log($"Log directory: {AppLog.LogDirectory}");

        _engine = new DictationEngine(_settings, Log);
        _engine.TextUpdated += OnTextUpdated;
        _engine.Stopped += OnEngineStopped;
        _engine.Level += OnLevel;
        _engine.ModelDownloadProgress += OnModelDownloadProgress;

        // The hotkey lives on an invisible helper window so it works in the tray too.
        _hotkeyWindow = new HotkeyWindow();
        _hotkeyWindow.Show();
        _hotkeys = new HotkeyManager(_hotkeyWindow, Log);
        if (_hotkeys.Configure(_settings.HotkeyModifier, _settings.HotkeyKey))
        {
            HotkeyText.Text = HotkeyLabel(_settings);
            _hotkeys.Toggled += OnHotkeyToggled;
            _hotkeys.HoldStart += OnHoldStart;
            _hotkeys.HoldEnd += OnHoldEnd;
        }
        else
        {
            HotkeyText.Text = "Горячая клавиша не зарегистрирована. Использовать кнопки.";
            Log("Горячая клавиша не зарегистрирована; причина указана выше в журнале.");
        }
        _hotkeys.SetHoldMode(_settings.HoldToDictate);
        Log($"Приложение готово. hotkey={_settings.HotkeyModifier}+{_settings.HotkeyKey} hold={_settings.HoldToDictate} " +
            $"model={_settings.Model} device={_settings.Device} lang={_settings.Language} " +
            $"mic={_settings.MicDeviceName ?? "default"}");

        _tray = new DictationTray(Autostart.IsEnabled(), _settings.HoldToDictate, "Dictate: готов");
        _tray.ShowRequested += ShowFromTray;
        _tray.AutostartToggled += on => AutostartCheck.IsChecked = on;
        _tray.HoldModeToggled += on => HoldCheck.IsChecked = on;
        _tray.ExitRequested += ExitApp;

        LoadMicList(select: _settings.MicDeviceName);
        LoadSettingsToUi();
        RefreshModelStatus();
    }

    private void Log(string line)
    {
        AppLog.WriteApp(line);
        Dispatcher.BeginInvoke(() => StatusText.Text = line);
    }

    private void LoadSettingsToUi()
    {
        _loadingUi = true;
        try
        {
            LanguageCombo.ItemsSource = Languages;
            LanguageCombo.SelectedItem = Languages.Contains(_settings.Language) ? _settings.Language : "ru";

            HoldCheck.IsChecked = _settings.HoldToDictate;
            AutostartCheck.IsChecked = Autostart.IsEnabled();

            NoiseSuppressionCheck.IsChecked = _settings.EnableNoiseSuppression;
            HighPassCheck.IsChecked = _settings.EnableHighPass;
            NoiseGateCheck.IsChecked = _settings.EnableNoiseGate;

            ThresholdBox.Text = _settings.SilenceThreshold.ToString("0.###", CultureInfo.InvariantCulture);
            SilenceMsBox.Text = _settings.SilenceMs.ToString(CultureInfo.InvariantCulture);
            MinPhraseBox.Text = _settings.MinPhraseMs.ToString(CultureInfo.InvariantCulture);
            MaxPhraseBox.Text = _settings.MaxPhraseMs.ToString(CultureInfo.InvariantCulture);
            PreRollBox.Text = _settings.PreRollMs.ToString(CultureInfo.InvariantCulture);
            TrailTrimBox.Text = _settings.TrailTrimMs.ToString(CultureInfo.InvariantCulture);
            PartialIntervalBox.Text = _settings.PartialIntervalMs.ToString(CultureInfo.InvariantCulture);

            float gain = Math.Clamp(_settings.MicGain, 1f, 10f);
            if (gain != _settings.MicGain)
            {
                _settings.MicGain = gain;
                _settings.Save();
            }
            MicGainSlider.Value = gain;
            MicGainText.Text = gain.ToString("0.0", CultureInfo.InvariantCulture) + "x";

            // Last: seed the model combo from the saved model (the full list
            // is available on CPU); fall back to the first model otherwise.
            ModelCombo.ItemsSource = Models;
            ModelCombo.SelectedItem = Models.Contains(_settings.Model) ? _settings.Model : Models[0];
            if (ModelCombo.SelectedItem is string model && model != _settings.Model)
            {
                _settings.Model = model;
                _settings.Save();
            }
        }
        finally
        {
            _loadingUi = false;
        }
    }

    private void LoadMicList(string? select)
    {
        _loadingUi = true;
        try
        {
            var mics = DictationEngine.GetMics();
            MicCombo.ItemsSource = mics.Select(m => m.Name).ToList();
            MicCombo.SelectedItem = null;
            foreach (var (index, name) in mics)
            {
                if (name == select || (select == null && index == 0))
                {
                    MicCombo.SelectedItem = name;
                    break;
                }
            }
            if (MicCombo.SelectedItem == null && MicCombo.Items.Count > 0)
                MicCombo.SelectedIndex = 0;
        }
        finally
        {
            _loadingUi = false;
        }
        if (MicCombo.SelectedItem is string n && !string.IsNullOrEmpty(n))
        {
            _settings.MicDeviceName = n;
            _settings.Save();
        }
    }

    private void RefreshMicsButton_Click(object sender, RoutedEventArgs e) =>
        LoadMicList(_settings.MicDeviceName);

    private void MicCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loadingUi || MicCombo.SelectedItem is not string name)
            return;
        _settings.MicDeviceName = name;
        _settings.Save();
        _engine.Configure(_settings);
        StatusText.Text = $"Микрофон: {name}";
    }

    private void ModelCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loadingUi || ModelCombo.SelectedItem is not string model)
            return;
        _settings.Model = model;
        _settings.Save();
        _engine.Configure(_settings);
        StatusText.Text = $"Модель: {model}";
        RefreshModelStatus();
    }

    /// <summary>Approximate first-run download size of a model, for the status row.</summary>
    private static string ApproxModelSize(string model) =>
        string.Equals(model, TinyAsrModel.Id, StringComparison.OrdinalIgnoreCase) ? "39 MiB" : "231 MiB";

    private static bool IsModelDownloaded(string model)
    {
        if (string.Equals(model, TinyAsrModel.Id, StringComparison.OrdinalIgnoreCase))
            return new TinyAsrModel().IsDownloaded();
        return new GigaAmV4Int8Model().IsDownloaded();
    }

    /// <summary>
    /// Shows whether the selected model's weights are present locally. The
    /// package ships no weights: the first-run download (~231 MiB / ~39 MiB)
    /// must be visible to the user before they press "Начать диктовку".
    /// </summary>
    private void RefreshModelStatus()
    {
        if (_loadingUi || ModelCombo.SelectedItem is not string model)
            return;
        if (_engine.IsModelInitializing)
            return; // the download/load progress UI owns the row right now

        bool downloaded = IsModelDownloaded(model);
        DownloadBar.Visibility = Visibility.Collapsed;
        DownloadBar.Value = 0;
        DownloadButton.Visibility = downloaded ? Visibility.Collapsed : Visibility.Visible;
        DownloadButton.IsEnabled = true;
        ModelStatusText.Text = downloaded
            ? $"Модель {model}: скачана"
            : $"Модель {model} не скачана (~{ApproxModelSize(model)}). " +
              "Скачайте кнопкой или начните диктовку — веса скачаются автоматически.";
        if (!downloaded && !_engine.IsRunning)
            _tray.SetStatus($"Dictate: модель {model} не скачана (~{ApproxModelSize(model)})");
    }

    private async void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (ModelCombo.SelectedItem is not string model)
            return;
        DownloadButton.IsEnabled = false;
        DownloadBar.Visibility = Visibility.Visible;
        DownloadBar.Value = 0;
        ModelStatusText.Text = "Скачивание модели...";
        _tray.SetStatus("Dictate: скачивание модели...");
        Log($"Скачивание модели {model} (~{ApproxModelSize(model)})...");
        try
        {
            // Shares the engine's download/load task with a dictation start:
            // the button and the engine never race on the same model files.
            await _engine.EnsureTranscriberAsync();
            RefreshModelStatus();
        }
        catch (OperationCanceledException)
        {
            Log("Скачивание прервано: выбрана другая модель или настройки.");
            RefreshModelStatus();
        }
        catch (Exception ex)
        {
            Log($"Скачивание модели {model} не удалось: {ex.Message}");
            DownloadBar.Visibility = Visibility.Collapsed;
            DownloadBar.Value = 0;
            DownloadButton.IsEnabled = true;
            ModelStatusText.Text =
                $"Не удалось скачать модель {model}. Проверьте интернет-соединение и повторите.";
        }
        if (!_engine.IsRunning)
            _tray.SetStatus("Dictate: готов");
    }

    /// <summary>First-run model download progress (engine thread) → progress bar.</summary>
    private void OnModelDownloadProgress(string file, int pct)
    {
        Dispatcher.BeginInvoke(() =>
        {
            DownloadBar.Visibility = Visibility.Visible;
            DownloadBar.Value = pct;
            ModelStatusText.Text = $"Скачивание модели: {file} — {pct}%";
            if (!_engine.IsRunning)
                _tray.SetStatus($"Dictate: скачивание модели {pct}%");
        });
    }

    private void LanguageCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loadingUi || LanguageCombo.SelectedItem is not string language)
            return;
        _settings.Language = language;
        _settings.Save();
        _engine.Configure(_settings);
        StatusText.Text = $"Язык: {language}";
    }

    private void VadBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            CommitVadBox((TextBox)sender);
    }

    private void VadBox_LostFocus(object sender, RoutedEventArgs e)
    {
        CommitVadBox((TextBox)sender);
    }

    /// <summary>
    /// Commits one VAD field: parse (comma accepted as decimal separator), clamp
    /// to sane bounds, persist and apply. On a parse failure the field is
    /// restored from the saved value.
    /// </summary>
    private void CommitVadBox(TextBox box)
    {
        if (_loadingUi)
            return;

        string raw = box.Text.Trim().Replace(',', '.');
        if (box == ThresholdBox)
        {
            if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var threshold))
            {
                box.Text = VadValueText(box);
                return;
            }
            _settings.SilenceThreshold = Math.Clamp(threshold, 0.001f, 0.2f);
        }
        else
        {
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
            {
                box.Text = VadValueText(box);
                return;
            }
            if (box == SilenceMsBox)
            {
                _settings.SilenceMs = Math.Clamp(v, 100, 5000);
            }
            else if (box == MinPhraseBox)
            {
                _settings.MinPhraseMs = Math.Clamp(v, 100, 10000);
                _settings.MaxPhraseMs = Math.Max(_settings.MaxPhraseMs, _settings.MinPhraseMs);
            }
            else if (box == MaxPhraseBox)
            {
                _settings.MaxPhraseMs = Math.Clamp(v, 500, 60000);
                _settings.MinPhraseMs = Math.Min(_settings.MinPhraseMs, _settings.MaxPhraseMs);
            }
            else if (box == PreRollBox)
            {
                _settings.PreRollMs = Math.Clamp(v, 0, 2000);
            }
            else if (box == PartialIntervalBox)
            {
                _settings.PartialIntervalMs = Math.Clamp(v, 500, 5000);
            }
            else // TrailTrimBox
            {
                _settings.TrailTrimMs = Math.Clamp(v, 0, 2000);
            }
        }

        _settings.Save();
        _engine.Configure(_settings);
        box.Text = VadValueText(box); // echo the clamped value
        StatusText.Text = "Детекция фраз: сохранено";
        Log($"VAD: threshold={_settings.SilenceThreshold:0.###} silence={_settings.SilenceMs} ms " +
            $"min={_settings.MinPhraseMs} ms max={_settings.MaxPhraseMs} ms " +
            $"preroll={_settings.PreRollMs} ms trailtrim={_settings.TrailTrimMs} ms " +
            $"partial={_settings.PartialIntervalMs} ms");
    }

    private string VadValueText(TextBox box)
    {
        if (box == ThresholdBox)
            return _settings.SilenceThreshold.ToString("0.###", CultureInfo.InvariantCulture);
        if (box == SilenceMsBox)
            return _settings.SilenceMs.ToString(CultureInfo.InvariantCulture);
        if (box == MinPhraseBox)
            return _settings.MinPhraseMs.ToString(CultureInfo.InvariantCulture);
        if (box == MaxPhraseBox)
            return _settings.MaxPhraseMs.ToString(CultureInfo.InvariantCulture);
        if (box == PreRollBox)
            return _settings.PreRollMs.ToString(CultureInfo.InvariantCulture);
        if (box == PartialIntervalBox)
            return _settings.PartialIntervalMs.ToString(CultureInfo.InvariantCulture);
        return _settings.TrailTrimMs.ToString(CultureInfo.InvariantCulture);
    }

    private void HoldCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingUi)
            return;
        bool hold = HoldCheck.IsChecked == true;
        _settings.HoldToDictate = hold;
        _settings.Save();
        _hotkeys.SetHoldMode(hold);
        _tray.SetHoldChecked(hold);
        HotkeyText.Text = HotkeyLabel(_settings);
    }

    private static string HotkeyLabel(AppSettings s)
    {
        string verb = s.HoldToDictate ? "удерживайте" : "нажмите";
        string target = s.HoldToDictate ? "диктовки" : "стоп/старт";
        return $"Горячая клавиша: {s.HotkeyModifier}+{s.HotkeyKey} ({verb} для {target})";
    }

    private void FilterCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingUi)
            return;
        _settings.EnableNoiseSuppression = NoiseSuppressionCheck.IsChecked == true;
        _settings.EnableHighPass = HighPassCheck.IsChecked == true;
        _settings.EnableNoiseGate = NoiseGateCheck.IsChecked == true;
        _settings.Save();
        // Filters are (re)created in StartCapture, so changes apply on the next
        // dictation start; no engine reconfigure needed here.
        StatusText.Text = "Очистка голоса: сохранено (применится при следующем запуске)";
    }

    /// <summary>Live mic level (post-gain RMS) from the engine. VU-like envelope
    /// follower (fast attack, slow release) so the meter tracks voice energy
    /// smoothly instead of jittering on each syllable.</summary>
    private void OnLevel(float rms)
    {
        float a = rms > _levelEnv ? 0.5f : 0.15f;
        _levelEnv = a * rms + (1f - a) * _levelEnv;
        float env = _levelEnv;
        Dispatcher.BeginInvoke(() => LevelBar.Value = Math.Min(1.0, env * 4f));
    }

    private void MicGainSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // Fires during InitializeComponent (Minimum coerces Value) before _settings loads.
        if (_loadingUi || _settings == null)
            return;
        float gain = (float)Math.Round(e.NewValue, 1);
        _settings.MicGain = gain;
        MicGainText.Text = gain.ToString("0.0", CultureInfo.InvariantCulture) + "x";
        _settings.Save();
        StatusText.Text = $"Усиление микрофона: {gain:0.0}x";
    }

    private void AutostartCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingUi)
            return;
        bool on = AutostartCheck.IsChecked == true;
        Autostart.Set(on);
        _settings.AutoStart = on;
        _settings.Save();
        _tray.SetAutostartChecked(on);
    }

    private void StartButton_Click(object sender, RoutedEventArgs e) => StartDictation();

    private void StopButton_Click(object sender, RoutedEventArgs e) => StopDictation();

    private void StartDictation()
    {
        if (_engine.IsRunning)
            return;
        _dictationHasInsertedText = false;
        _lastInserted = string.Empty;
        _livePhraseText = string.Empty;
        SetRunningUi(true);
        Log("Запуск диктовки...");
        try
        {
            _engine.Start();
            SetStatus("Слушаю. Переключитесь в нужное окно и говорите.");
            _tray.SetStatus("Dictate: диктовка активна");
            _tray.SetRecording(true);
        }
        catch (Exception ex)
        {
            Log($"Ошибка запуска: {ex}");
            SetRunningUi(false);
        }
    }

    private void StopDictation()
    {
        if (!_engine.IsRunning)
            return;
        SetRunningUi(false);
        Log("Останавливаю...");
        Task.Run(() => _engine.Stop());
    }

    private void SetStatus(string text)
    {
        StatusText.Text = text;
    }

    private void SetRunningUi(bool running)
    {
        StartButton.IsEnabled = !running;
        StopButton.IsEnabled = running;
    }

    private void OnHotkeyToggled()
    {
        Log("Горячая клавиша: toggle");
        if (_engine.IsRunning)
            StopDictation();
        else
            StartDictation();
    }

    private void OnHoldStart()
    {
        Log("Горячая клавиша: удержание (старт)");
        if (!_engine.IsRunning)
            StartDictation();
    }

    private void OnHoldEnd()
    {
        Log("Горячая клавиша: отпускание (стоп)");
        if (_engine.IsRunning)
            StopDictation();
    }

    private void OnTextUpdated(DictationTextUpdate update)
    {
        Dispatcher.BeginInvoke(() =>
        {
            bool ok = true;
            if (update.Text.Length > 0)
            {
                string textToInsert = update.Text;
                if (update.IsFirstChunk && _dictationHasInsertedText && !char.IsWhiteSpace(textToInsert[0]))
                    textToInsert = " " + textToInsert;

                string inserted;
                if (update.IsFirstChunk)
                {
                    (ok, inserted) = TextInserter.InsertPhrase(textToInsert, _lastInserted);
                }
                else
                {
                    ok = TextInserter.Insert(textToInsert) || TextInserter.InsertClipboard(textToInsert);
                    inserted = ok ? textToInsert : string.Empty;
                }

                _dictationHasInsertedText = true;
                if (inserted.Length > 0)
                {
                    _lastInserted = CombineTail(_lastInserted, inserted);
                    _livePhraseText += inserted;
                }
            }

            if (update.FinalPhrase is string finalText)
            {
                string phrase = string.IsNullOrWhiteSpace(finalText) ? _livePhraseText.Trim() : finalText;
                if (phrase.Length > 0)
                {
                    PhraseList.Items.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {phrase}");
                    _lastPhrase = phrase;
                    try
                    {
                        TranscriptStore.Save(phrase);
                        _lastPhraseSaved = true;
                    }
                    catch
                    {
                        _lastPhraseSaved = false;
                    }
                }
                _livePhraseText = string.Empty;
                StatusText.Text = ok
                    ? $"Фраза завершена: {phrase}"
                    : $"Распознано (вставка не удалась): {phrase}";
            }
            else if (update.Text.Length > 0)
            {
                StatusText.Text = $"Распознано: {_livePhraseText.Trim()}";
            }
        });
    }

    private void OnEngineStopped()
    {
        Dispatcher.BeginInvoke(() =>
        {
            SetRunningUi(false);
            _levelEnv = 0;
            LevelBar.Value = 0;
            string pending = _livePhraseText.Trim();
            if (pending.Length > 0)
            {
                try
                {
                    TranscriptStore.Save(pending);
                    _lastPhrase = pending;
                    _lastPhraseSaved = true;
                }
                catch
                {
                    _lastPhraseSaved = false;
                }
                _livePhraseText = string.Empty;
            }
            string last = _lastPhrase;
            if (last.Length > 0 && !_lastPhraseSaved)
            {
                // "on stop saves the last recognized text"
                try
                {
                    TranscriptStore.Save(last);
                    _lastPhraseSaved = true;
                }
                catch
                {
                    // non-fatal
                }
            }
            StatusText.Text = last.Length > 0
                ? $"Остановлено. Последний распознанный текст сохранён: {last}"
                : "Остановлено.";
            _lastPhrase = string.Empty;
            _lastPhraseSaved = false;
            _tray.SetStatus("Dictate: готов");
            _tray.SetRecording(false);
            RefreshModelStatus(); // e.g. the first-run download finished or failed during dictation
        });
    }

    private void ShowFromTray()
    {
        Show();
        ShowInTaskbar = true;
        Activate();
    }

    private void ExitApp()
    {
        if (_exiting)
            return;
        _exiting = true;
        _engine.Stop();
        _engine.Dispose();
        _hotkeys.Dispose();
        _tray.Dispose();
        try { _hotkeyWindow.Close(); } catch { }
        Application.Current.Shutdown();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_exiting)
        {
            base.OnClosing(e);
            return;
        }
        // Hide to tray instead of closing.
        e.Cancel = true;
        Hide();
        ShowInTaskbar = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!_exiting)
        {
            _engine.Dispose();
            _hotkeys.Dispose();
            _tray.Dispose();
            try { _hotkeyWindow.Close(); } catch { }
        }
        base.OnClosed(e);
    }

    private static string CombineTail(string previous, string added)
    {
        string combined = (previous + " " + added).Trim();
        const int max = 128;
        return combined.Length > max ? combined[^max..] : combined;
    }

}
