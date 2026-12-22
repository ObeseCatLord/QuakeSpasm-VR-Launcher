using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.Diagnostics;
using QuakeSpasmLauncher.Core.Models;
using QuakeSpasmLauncher.Core.Services;

namespace QuakeSpasmLauncher;

public sealed class MainWindow : Window
{
    private readonly DiscoveryService _discovery = new();
    private readonly CommandBuilder _commandBuilder = new();
    private readonly CommandParser _commandParser = new();
    private readonly ProcessLauncher _processLauncher = new();
    private readonly GlobalConfigService _globalConfig = new();
    private readonly LauncherSettingsStore _settingsStore = new();
    private readonly UpdateService _updateService = new();
    private readonly UpdateHelperService _updateHelper = new();
    private readonly List<Process> _runningProcesses = [];
    private LauncherSettings _settings;
    private IReadOnlyList<EngineOption> _engines = [];
    private IReadOnlyList<GameMod> _mods = [];
    private bool _syncing;
    private bool _updating;
    private bool _closed;
    private CancellationTokenSource? _updateCheckCancellation;
    private UpdateOptions? _lastCheckOptions;
    private readonly DispatcherTimer _updateCheckTimer = new() { Interval = TimeSpan.FromMinutes(5) };

    private readonly TextBox _gameDirectory = new();
    private readonly ComboBox _engine = new();
    private readonly ComboBox _mod = new();
    private readonly Dictionary<LaunchMode, RadioButton> _modeButtons = [];
    private readonly CheckBox _enableVr = new();
    private readonly ComboBox _serverAddress = new();
    private readonly TextBox _playerName = new();
    private readonly TextBox _startMap = new();
    private readonly TextBox _maxPlayers = new();
    private readonly CheckBox _coop = new();
    private readonly CheckBox _deathmatch = new();
    private readonly CheckBox _cheats = new();
    private readonly CheckBox _noFriendlyFire = new();
    private readonly CheckBox _skipDemos = new();
    private readonly CheckBox _enhancedModels = new();
    private readonly ComboBox _desktopResolution = new();
    private readonly CheckBox _fullscreen = new();
    private readonly CheckBox _useGlobalConfig = new();
    private readonly TextBox _hostIp = new();
    private readonly TextBox _maxPacketSize = new();
    private readonly TextBox _customArguments = new();
    private readonly TextBox _openXrRuntime = new();
    private readonly TextBox _vrOverride = new();
    private readonly TextBox _ldPreload = new();
    private readonly TextBox _display = new();
    private readonly CheckBox _useLinuxVrEnvironment = new();
    private readonly TextBox _extraEnvironment = new();
    private readonly TextBox _updateBaseUrl = new();
    private readonly TextBox _updateLog = new();
    private readonly TextBlock _updateAvailability = new() { Text = "Updates: not checked", TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _availableUpdates = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 180, IsVisible = false };
    private TextBlock? _availableUpdatesLabel;
    private readonly TextBox _commandText = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _updateBanner = new()
    {
        Foreground = Brushes.Red,
        FontWeight = FontWeight.Bold,
        FontSize = 20,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        Margin = new Avalonia.Thickness(12, 8, 12, 0),
        IsVisible = false
    };
    private readonly Button _launchButton = new();
    private readonly Button _updateButton = new();
    private TextBlock? _serverLabel;
    private Control? _serverControl;
    private TextBlock? _startMapLabel;
    private TextBlock? _maxPlayersLabel;
    private TextBlock? _networkingLabel;
    private TextBlock? _hostOptionsLabel;
    private TextBlock? _desktopVideoLabel;
    private Control? _hostOptionsControl;
    private Control? _networkingControl;
    private Control? _desktopVideoControl;
    private static readonly LaunchModeItem[] LaunchModeItems =
    [
        new(LaunchMode.Singleplayer, "Singleplayer"),
        new(LaunchMode.JoinMultiplayer, "Join Server"),
        new(LaunchMode.HostListenServer, "Host Multiplayer"),
        new(LaunchMode.HostDedicatedServer, "Dedicated Server")
    ];
    private static readonly string[] DesktopResolutionItems =
    [
        "800x600",
        "1024x768",
        "1280x720",
        "1366x768",
        "1600x900",
        "1920x1080",
        "2560x1440",
        "3840x2160"
    ];

    public MainWindow()
    {
        Title = "QuakeSpasm Launcher";
        Width = 1120;
        Height = 820;
        MinWidth = 900;
        MinHeight = 680;

        _settings = _settingsStore.Load();
        if (string.IsNullOrWhiteSpace(_settings.GameDirectory))
        {
            _settings.GameDirectory = GameLocator.GetDefaultGameDirectory();
        }

        NormalizeSavedServers(includeCurrentServer: true);
        Content = BuildLayout();
        RefreshDiscovery();
        SyncControlsFromSettings(updateCommand: true);
        Opened += (_, _) =>
        {
            _updateCheckTimer.Start();
            QueueUpdateCheck();
            ShowFailedUpdate();
        };
        _updateCheckTimer.Tick += (_, _) =>
        {
            if (_updateCheckCancellation is null) QueueUpdateCheck();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _updateCheckTimer.Stop();
            _updateCheckCancellation?.Cancel();
        };
    }

    private Control BuildLayout()
    {
        var root = new DockPanel();
        DockPanel.SetDock(_updateBanner, Dock.Top);
        root.Children.Add(_updateBanner);
        var bottom = new StackPanel { Spacing = 6, Margin = new Avalonia.Thickness(12) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        bottom.Children.Add(new TextBlock { Text = "Generated command", FontWeight = FontWeight.SemiBold });
        _commandText.AcceptsReturn = true;
        _commandText.TextWrapping = TextWrapping.Wrap;
        _commandText.MinHeight = 76;
        _commandText.FontFamily = new FontFamily("monospace");
        _commandText.TextChanged += (_, _) => HandleCommandEdited();
        bottom.Children.Add(_commandText);
        _status.TextWrapping = TextWrapping.Wrap;
        bottom.Children.Add(_status);
        bottom.Children.Add(_updateAvailability);
        root.Children.Add(bottom);

        var main = new StackPanel { Spacing = 14, Margin = new Avalonia.Thickness(12) };
        main.Children.Add(BuildGameSection());
        main.Children.Add(BuildLaunchSection());
        main.Children.Add(BuildAdvancedSection());
        main.Children.Add(BuildUpdateSection());

        root.Children.Add(new ScrollViewer { Content = main });
        return root;
    }

    private Control BuildGameSection()
    {
        var grid = CreateFormGrid();
        var row = 0;
        AddRow(grid, row++, "Game folder", BuildHorizontal(_gameDirectory, Button("Rescan", (_, _) => RescanClicked())));
        AddRow(grid, row++, "Engine", _engine);
        AddRow(grid, row++, "Mod", _mod);

        _gameDirectory.TextChanged += (_, _) => HandleControlsChanged();
        _engine.SelectionChanged += (_, _) => HandleControlsChanged();
        _mod.SelectionChanged += (_, _) => HandleControlsChanged();

        return Section("Game", grid);
    }

    private Control BuildLaunchSection()
    {
        var grid = CreateFormGrid();
        var row = 0;
        AddRow(grid, row++, "Mode", BuildModePicker());
        _serverControl = BuildServerPicker();
        _serverLabel = AddRow(grid, row++, "Server", _serverControl);
        AddRow(grid, row++, "Player name", _playerName);
        _startMapLabel = AddRow(grid, row++, "Start map", _startMap);
        _maxPlayersLabel = AddRow(grid, row++, "Max players", _maxPlayers);
        _networkingControl = BuildHorizontal(_hostIp, _maxPacketSize);
        _networkingLabel = AddRow(grid, row++, "Networking", _networkingControl);
        AddRow(grid, row++, "Launch options", BuildWrap(_enableVr, _useGlobalConfig, _skipDemos, _enhancedModels));
        _desktopVideoControl = BuildHorizontal(_desktopResolution, _fullscreen);
        _desktopVideoLabel = AddRow(grid, row++, "Desktop video", _desktopVideoControl);
        _hostOptionsControl = BuildWrap(_coop, _deathmatch, _cheats, _noFriendlyFire);
        _hostOptionsLabel = AddRow(grid, row++, "Host options", _hostOptionsControl);
        AddRow(grid, row++, "Custom args", _customArguments);

        _enableVr.Content = "VR";
        _useGlobalConfig.Content = "Global cfg";
        _coop.Content = "Coop";
        _deathmatch.Content = "Deathmatch";
        _cheats.Content = "Cheats";
        _noFriendlyFire.Content = "No friendly fire";
        _skipDemos.Content = "Skip Demos";
        _enhancedModels.Content = "Enhanced Models";
        _desktopResolution.IsEditable = true;
        _desktopResolution.PlaceholderText = "Resolution";
        _desktopResolution.ItemsSource = DesktopResolutionItems;
        _fullscreen.Content = "Fullscreen";
        _hostIp.PlaceholderText = "-ip value";
        _maxPacketSize.PlaceholderText = "-maxpacketsize value";
        _customArguments.AcceptsReturn = true;
        _customArguments.MinHeight = 58;
        _customArguments.TextWrapping = TextWrapping.Wrap;

        _serverAddress.IsEditable = true;
        _serverAddress.PlaceholderText = "IP address or domain";
        _serverAddress.ItemsSource = _settings.SavedServerAddresses;
        _serverAddress.SelectionChanged += (_, _) => HandleServerAddressChanged();
        _serverAddress.PropertyChanged += (_, args) =>
        {
            if (args.Property == ComboBox.TextProperty)
            {
                HandleServerAddressChanged();
            }
        };

        WireControlChanged(_playerName, _startMap, _maxPlayers, _hostIp, _maxPacketSize, _customArguments);
        WireControlChanged(_desktopResolution, _enableVr, _useGlobalConfig, _coop, _deathmatch, _cheats, _noFriendlyFire, _skipDemos, _enhancedModels, _fullscreen);
        _desktopResolution.PropertyChanged += (_, args) =>
        {
            if (args.Property == ComboBox.TextProperty)
            {
                HandleControlsChanged();
            }
        };

        _launchButton.Content = "Launch";
        _launchButton.Click += (_, _) => LaunchClicked();
        var saveButton = Button("Save settings", (_, _) => SaveSettingsClicked());

        return Section("Launch", new StackPanel { Spacing = 10, Children = { grid, BuildHorizontal(_launchButton, saveButton) } });
    }

    private Control BuildAdvancedSection()
    {
        var grid = CreateFormGrid();
        var row = 0;
        _useLinuxVrEnvironment.Content = "Use Linux VR environment setup";
        AddRow(grid, row++, "Linux VR", _useLinuxVrEnvironment);
        AddRow(grid, row++, "DISPLAY", _display);
        AddRow(grid, row++, "XR runtime", _openXrRuntime);
        AddRow(grid, row++, "VR override", _vrOverride);
        AddRow(grid, row++, "LD_PRELOAD", _ldPreload);
        AddRow(grid, row++, "Extra env", _extraEnvironment);

        _extraEnvironment.AcceptsReturn = true;
        _extraEnvironment.MinHeight = 70;
        _extraEnvironment.TextWrapping = TextWrapping.Wrap;
        _extraEnvironment.PlaceholderText = "KEY=value, one per line";

        WireControlChanged(_useLinuxVrEnvironment, _display, _openXrRuntime, _vrOverride, _ldPreload, _extraEnvironment);

        return new Expander
        {
            Header = "Advanced environment",
            Content = Section(null, grid),
            IsExpanded = false
        };
    }

    private Control BuildUpdateSection()
    {
        var grid = CreateFormGrid();
        var row = 0;
        AddRow(grid, row++, "Update URL", _updateBaseUrl);
        _updateButton.Content = "Run update";
        _updateButton.Click += async (_, _) => await RunUpdateClickedAsync();
        AddRow(grid, row++, "Updater", _updateButton);
        _availableUpdatesLabel = AddRow(grid, row++, "Available updates", _availableUpdates);
        _availableUpdatesLabel.IsVisible = false;
        _updateLog.AcceptsReturn = true;
        _updateLog.IsReadOnly = true;
        _updateLog.MinHeight = 130;
        _updateLog.TextWrapping = TextWrapping.Wrap;
        AddRow(grid, row++, "Update log", _updateLog);

        _updateBaseUrl.TextChanged += (_, _) => HandleControlsChanged();
        return Section("Updates", grid);
    }

    private void RefreshDiscovery()
    {
        var directory = _settings.GameDirectory;
        _engines = _discovery.FindEngines(directory);
        _mods = _discovery.FindMods(directory);
        _engine.ItemsSource = _engines;
        _mod.ItemsSource = _mods;

        if (_engines.Count > 0 && !_engines.Any(engine => SamePath(engine.Path, _settings.EnginePath)))
        {
            _settings.EnginePath = PickDefaultEngine(_engines, _settings.EnableVr).Path;
        }

        if (_mods.Count > 0 && !_mods.Any(mod => mod.Name.Equals(_settings.ModName, StringComparison.OrdinalIgnoreCase)))
        {
            _settings.ModName = _mods.FirstOrDefault(mod => mod.IsVanilla)?.Name ?? _mods[0].Name;
        }
    }

    private void SyncControlsFromSettings(bool updateCommand)
    {
        _syncing = true;
        try
        {
            _gameDirectory.Text = _settings.GameDirectory;
            _engine.SelectedItem = _engines.FirstOrDefault(engine => SamePath(engine.Path, _settings.EnginePath));
            _mod.SelectedItem = _mods.FirstOrDefault(mod => mod.Name.Equals(_settings.ModName, StringComparison.OrdinalIgnoreCase));
            if (!_modeButtons.TryGetValue(_settings.LaunchMode, out var selectedMode))
            {
                _settings.LaunchMode = LaunchMode.JoinMultiplayer;
                selectedMode = _modeButtons[LaunchMode.JoinMultiplayer];
            }

            selectedMode.IsChecked = true;
            EnsureJoinServerSelected();
            _enableVr.IsChecked = _settings.EnableVr;
            _serverAddress.ItemsSource = _settings.SavedServerAddresses;
            _serverAddress.Text = _settings.ServerAddress;
            _playerName.Text = _settings.PlayerName;
            _startMap.Text = _settings.StartMap;
            _maxPlayers.Text = _settings.MaxPlayers.ToString();
            _coop.IsChecked = _settings.Coop;
            _deathmatch.IsChecked = _settings.Deathmatch;
            _cheats.IsChecked = _settings.Cheats;
            _noFriendlyFire.IsChecked = _settings.NoFriendlyFire;
            _skipDemos.IsChecked = !_settings.StartDemos;
            _enhancedModels.IsChecked = _settings.EnhancedModels;
            _desktopResolution.Text = _settings.DesktopResolution;
            _fullscreen.IsChecked = _settings.Fullscreen;
            _useGlobalConfig.IsChecked = _settings.UseGlobalConfig;
            _hostIp.Text = _settings.HostIp;
            _maxPacketSize.Text = _settings.MaxPacketSize;
            _customArguments.Text = _settings.CustomArguments;
            _useLinuxVrEnvironment.IsChecked = _settings.UseLinuxVrEnvironment;
            _display.Text = _settings.Display;
            _openXrRuntime.Text = _settings.OpenXrRuntimeJson;
            _vrOverride.Text = _settings.VrOverride;
            _ldPreload.Text = _settings.LdPreload;
            _extraEnvironment.Text = _settings.ExtraEnvironment;
            _updateBaseUrl.Text = _settings.UpdateBaseUrl;
            UpdateModeDependentVisibility();

            if (updateCommand)
            {
                UpdateCommandText();
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ReadControlsIntoSettings()
    {
        _settings.GameDirectory = _gameDirectory.Text?.Trim() ?? "";
        if (_engine.SelectedItem is EngineOption engine)
        {
            _settings.EnginePath = engine.Path;
        }

        if (_mod.SelectedItem is GameMod mod)
        {
            _settings.ModName = mod.Name;
        }

        _settings.LaunchMode = GetSelectedMode();

        _settings.EnableVr = _enableVr.IsChecked == true;
        _settings.ServerAddress = _serverAddress.Text?.Trim() ?? "";
        _settings.PlayerName = _playerName.Text ?? "";
        _settings.StartMap = _startMap.Text?.Trim() ?? "";
        _settings.MaxPlayers = int.TryParse(_maxPlayers.Text, out var maxPlayers) ? Math.Max(1, maxPlayers) : 16;
        _settings.Coop = _coop.IsChecked == true;
        _settings.Deathmatch = _deathmatch.IsChecked == true;
        _settings.Cheats = _cheats.IsChecked == true;
        _settings.NoFriendlyFire = _noFriendlyFire.IsChecked == true;
        _settings.StartDemos = _skipDemos.IsChecked != true;
        _settings.EnhancedModels = _enhancedModels.IsChecked == true;
        _settings.DesktopResolution = _desktopResolution.Text?.Trim() ?? "";
        _settings.Fullscreen = _fullscreen.IsChecked == true;
        _settings.UseGlobalConfig = _useGlobalConfig.IsChecked == true;
        _settings.HostIp = _hostIp.Text?.Trim() ?? "";
        _settings.MaxPacketSize = _maxPacketSize.Text?.Trim() ?? "";
        _settings.CustomArguments = _customArguments.Text ?? "";
        _settings.UseLinuxVrEnvironment = _useLinuxVrEnvironment.IsChecked == true;
        _settings.Display = _display.Text?.Trim() ?? "";
        _settings.OpenXrRuntimeJson = _openXrRuntime.Text?.Trim() ?? "";
        _settings.VrOverride = _vrOverride.Text?.Trim() ?? "";
        _settings.LdPreload = _ldPreload.Text?.Trim() ?? "";
        _settings.ExtraEnvironment = _extraEnvironment.Text ?? "";
        _settings.UpdateBaseUrl = _updateBaseUrl.Text?.Trim() ?? "";
    }

    private void HandleControlsChanged()
    {
        if (_syncing)
        {
            return;
        }

        ReadControlsIntoSettings();
        UpdateModeDependentVisibility();
        UpdateCommandText();
        if (_lastCheckOptions != new UpdateOptions(_settings.GameDirectory, _settings.UpdateBaseUrl))
            QueueUpdateCheck();
    }

    private void HandleServerAddressChanged()
    {
        if (_syncing)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_serverAddress.Text) &&
            GetSelectedMode() == LaunchMode.Singleplayer)
        {
            _syncing = true;
            try
            {
                _modeButtons[LaunchMode.JoinMultiplayer].IsChecked = true;
            }
            finally
            {
                _syncing = false;
            }
        }

        HandleControlsChanged();
    }

    private void HandleCommandEdited()
    {
        if (_syncing)
        {
            return;
        }

        try
        {
            var commandText = _commandText.Text ?? "";
            if (string.Equals(commandText, _commandBuilder.Build(_settings).GetDisplayCommand(), StringComparison.Ordinal))
            {
                return;
            }

            _settings = _commandParser.ApplyCommandText(commandText, _settings, _engines, _mods);
            SyncControlsFromSettings(updateCommand: false);
            _status.Text = "Command parsed into launcher options.";
        }
        catch (Exception ex)
        {
            _status.Text = "Command parse error: " + ex.Message;
        }
    }

    private void UpdateCommandText()
    {
        try
        {
            var command = _commandBuilder.Build(_settings);
            var wasSyncing = _syncing;
            _syncing = true;
            try
            {
                _commandText.Text = command.GetDisplayCommand();
            }
            finally
            {
                _syncing = wasSyncing;
            }

            _status.Text = _engines.Count == 0
                ? "No engine executable was found in the selected game folder."
                : $"{_mods.Count} mods detected. Ready.";
        }
        catch (Exception ex)
        {
            _status.Text = "Command build error: " + ex.Message;
        }
    }

    private void RescanClicked()
    {
        ReadControlsIntoSettings();
        RefreshDiscovery();
        SyncControlsFromSettings(updateCommand: true);
        QueueUpdateCheck();
    }

    private void SaveSettingsClicked()
    {
        ReadControlsIntoSettings();
        EnsureGlobalConfigIfEnabled();
        NormalizeSavedServers(includeCurrentServer: false);
        _settingsStore.Save(_settings);
        _status.Text = "Settings saved.";
    }

    // The helper runs while this window is closed, so its error is only in its log.
    private void ShowFailedUpdate()
    {
        try
        {
            var error = UpdateHelperService.ReadLastError(_settings.GameDirectory);
            if (error.Length > 0)
            {
                _status.Text = "The last update failed: " + error;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    private void LaunchClicked()
    {
        try
        {
            ReadControlsIntoSettings();
            EnsureGlobalConfigIfEnabled();
            NormalizeSavedServers(includeCurrentServer: false);
            var command = _commandBuilder.Build(_settings);
            _settingsStore.Save(_settings);
            var process = _processLauncher.Start(command);
            TrackLaunchedProcess(process);
            _status.Text = $"Started {Path.GetFileName(command.ExecutablePath)} with PID {process.Id}.";
        }
        catch (Exception ex)
        {
            _status.Text = "Could not launch: " + ex.Message;
        }
    }

    private Control BuildServerPicker()
    {
        return BuildHorizontal(
            _serverAddress,
            Button("Save server", (_, _) => SaveServerClicked()),
            Button("Delete", (_, _) => DeleteServerClicked()));
    }

    private Control BuildModePicker()
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var item in LaunchModeItems)
        {
            var button = new RadioButton
            {
                Content = item.Name,
                GroupName = "launch-mode",
                Margin = new Avalonia.Thickness(0, 0, 12, 6)
            };
            button.IsCheckedChanged += (_, _) => HandleModeChanged(item.Mode, button.IsChecked);
            _modeButtons.Add(item.Mode, button);
            panel.Children.Add(button);
        }

        return panel;
    }

    private void HandleModeChanged(LaunchMode mode, bool? isChecked)
    {
        if (_syncing || isChecked != true)
        {
            return;
        }

        _settings.LaunchMode = mode;
        EnsureJoinServerSelected();
        UpdateModeDependentVisibility();
        UpdateCommandText();
    }

    private void EnsureJoinServerSelected()
    {
        if (_settings.LaunchMode != LaunchMode.JoinMultiplayer ||
            !string.IsNullOrWhiteSpace(_settings.ServerAddress))
        {
            return;
        }

        var server = _settings.GetPreferredServerAddress();
        if (server.Length == 0)
        {
            return;
        }

        _settings.ServerAddress = server;
        var wasSyncing = _syncing;
        _syncing = true;
        try
        {
            _serverAddress.Text = server;
        }
        finally
        {
            _syncing = wasSyncing;
        }
    }

    private LaunchMode GetSelectedMode()
    {
        foreach (var (mode, button) in _modeButtons)
        {
            if (button.IsChecked == true)
            {
                return mode;
            }
        }

        return _settings.LaunchMode;
    }

    private void SaveServerClicked()
    {
        ReadControlsIntoSettings();
        var server = _settings.ServerAddress.Trim();
        if (server.Length == 0)
        {
            _status.Text = "Enter a server address before saving it.";
            return;
        }

        if (!_settings.SavedServerAddresses.Any(saved => saved.Equals(server, StringComparison.OrdinalIgnoreCase)))
        {
            _settings.SavedServerAddresses.Add(server);
        }

        NormalizeSavedServers();
        SyncControlsFromSettings(updateCommand: true);
        _settingsStore.Save(_settings);
        _status.Text = $"Saved server {server}.";
    }

    private void DeleteServerClicked()
    {
        ReadControlsIntoSettings();
        var server = _settings.ServerAddress.Trim();
        if (server.Length == 0)
        {
            _status.Text = "Select or type a saved server address to delete.";
            return;
        }

        var removed = _settings.SavedServerAddresses.RemoveAll(saved => saved.Equals(server, StringComparison.OrdinalIgnoreCase));
        NormalizeSavedServers(includeCurrentServer: false);
        SyncControlsFromSettings(updateCommand: true);
        _settingsStore.Save(_settings);
        _status.Text = removed > 0 ? $"Deleted saved server {server}." : $"Server {server} was not in the saved list.";
    }

    private void NormalizeSavedServers(bool includeCurrentServer = true)
    {
        var servers = _settings.SavedServerAddresses
            .Where(server => !string.IsNullOrWhiteSpace(server))
            .Select(server => server.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(server => server, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (includeCurrentServer && !string.IsNullOrWhiteSpace(_settings.ServerAddress) &&
            !servers.Any(server => server.Equals(_settings.ServerAddress.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            servers.Add(_settings.ServerAddress.Trim());
            servers.Sort(StringComparer.OrdinalIgnoreCase);
        }

        if (servers.Count == 0 && !string.IsNullOrWhiteSpace(LauncherSettings.DefaultServerAddress))
        {
            servers.Add(LauncherSettings.DefaultServerAddress);
        }

        _settings.SavedServerAddresses = servers;
    }

    private void EnsureGlobalConfigIfEnabled()
    {
        if (!_settings.UseGlobalConfig)
        {
            return;
        }

        _settings.GlobalConfigPath = _globalConfig.EnsureConfig(_settings, _settings.GlobalConfigPath);
    }

    private void TrackLaunchedProcess(Process process)
    {
        _runningProcesses.Add(process);
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => Dispatcher.UIThread.Post(() => HandleGameExited(process));

        if (process.HasExited)
        {
            Dispatcher.UIThread.Post(() => HandleGameExited(process));
        }
    }

    private void HandleGameExited(Process process)
    {
        if (!_runningProcesses.Remove(process))
        {
            return;
        }

        var executable = "Game";
        try
        {
            executable = Path.GetFileName(process.StartInfo.FileName);
        }
        catch
        {
            // The process may already be disposed by the platform-specific process implementation.
        }

        try
        {
            process.Dispose();
            _status.Text = $"{executable} exited.";
        }
        catch (Exception ex)
        {
            _status.Text = $"{executable} exit cleanup failed: {ex.Message}";
        }
    }

    private void QueueUpdateCheck()
    {
        if (_closed || _updating) return;
        _updateCheckCancellation?.Cancel();
        var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        _updateCheckCancellation = cancellation;
        var options = new UpdateOptions(_settings.GameDirectory, _settings.UpdateBaseUrl);
        _lastCheckOptions = options;
        _updateAvailability.Text = "Checking for updates...";
        _availableUpdates.Text = "";
        _availableUpdates.IsVisible = false;
        if (_availableUpdatesLabel is not null) _availableUpdatesLabel.IsVisible = false;
        _ = CheckUpdateAvailabilityAsync(options, cancellation);
    }

    private async Task CheckUpdateAvailabilityAsync(UpdateOptions options, CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(600, cancellation.Token);
            var result = await Task.Run(() => _updateService.CheckAsync(options, cancellation.Token), cancellation.Token);
            if (_closed || _updateCheckCancellation != cancellation) return;
            var groups = result.Available.GroupBy(update => update.Category).OrderBy(group => group.Key).Select(group =>
                $"{group.Count()} {group.Key switch { UpdateCategory.Engine => "QuakeSpasm VR file", UpdateCategory.Mods => "mod", _ => "other file" }}{(group.Count() == 1 ? "" : "s")}");
            _updateAvailability.Text = result.Available.Count == 0
                ? $"Up to date (checked {DateTime.Now:t})"
                : $"Updates available: {string.Join(", ", groups)} (checked {DateTime.Now:t})";
            _availableUpdates.Text = string.Join(Environment.NewLine, result.Available.Select(update =>
                update.Category == UpdateCategory.Mods
                    ? $"{(update.IsNewMod ? "New mod" : "Mod")}: {update.SourcePath} -> {update.DestinationPath}"
                    : update.DestinationPath));
            _availableUpdates.IsVisible = result.Available.Count > 0;
            var banner = UpdateBannerText.Classify(result.Available);
            _updateBanner.Text = UpdateBannerText.Text(banner);
            _updateBanner.IsVisible = banner != UpdateBanner.None;
            if (_availableUpdatesLabel is not null) _availableUpdatesLabel.IsVisible = _availableUpdates.IsVisible;
        }
        catch (Exception ex)
        {
            if (!_closed && _updateCheckCancellation == cancellation)
                _updateAvailability.Text = ex is OperationCanceledException
                    ? "Unable to check for updates: check timed out."
                    : "Unable to check for updates: " + ex.Message;
        }
        finally
        {
            if (_updateCheckCancellation == cancellation) _updateCheckCancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task RunUpdateClickedAsync()
    {
        try
        {
            ReadControlsIntoSettings();
            _settingsStore.Save(_settings);
        }
        catch (Exception ex)
        {
            _status.Text = "Could not save settings: " + ex.Message;
            return;
        }

        if (string.IsNullOrWhiteSpace(_settings.GameDirectory) || string.IsNullOrWhiteSpace(_settings.UpdateBaseUrl))
        {
            _status.Text = "Set the game folder and update URL first.";
            return;
        }

        if (_runningProcesses.Count > 0)
        {
            _status.Text = "Close the game before updating.";
            return;
        }

        _updating = true;
        _updateCheckCancellation?.Cancel();
        _updateCheckCancellation = null;
        _updateAvailability.Text = "Update in progress...";
        _updateButton.IsEnabled = false;
        _updateLog.Text = "";
        try
        {
            var helperLogPath = UpdateHelperService.GetLogPath(_settings.GameDirectory);
            var helperResult = _updateHelper.StartFromTemporaryCopy(new UpdateHelperStartOptions(
                _settings.GameDirectory,
                _settings.UpdateBaseUrl,
                helperLogPath));

            if (helperResult.Started)
            {
                _updateLog.Text =
                    $"Started update helper PID {helperResult.ProcessId}. Progress will be written to:{Environment.NewLine}{helperLogPath}{Environment.NewLine}" +
                    $"The launcher will close now and restart after the update finishes.{Environment.NewLine}";
                _status.Text = "Update helper started. Closing launcher so files can be replaced.";
                Close();
                return;
            }

            _updateLog.Text += helperResult.Message + Environment.NewLine;
            _updateLog.Text += "Falling back to in-process update. The launcher executable itself cannot be replaced by this fallback." + Environment.NewLine;
            var progress = new Progress<string>(line =>
            {
                Dispatcher.UIThread.Post(() => _updateLog.Text += line + Environment.NewLine);
            });
            await _updateService.RunAsync(new UpdateOptions(_settings.GameDirectory, _settings.UpdateBaseUrl), progress);
            RefreshDiscovery();
            SyncControlsFromSettings(updateCommand: true);
        }
        catch (Exception ex)
        {
            _updateLog.Text += "ERROR: " + ex.Message + Environment.NewLine;
        }
        finally
        {
            _updateButton.IsEnabled = true;
            _updating = false;
            QueueUpdateCheck();
        }
    }

    private static Grid CreateFormGrid()
    {
        return new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star)
            }
        };
    }

    private void UpdateModeDependentVisibility()
    {
        var mode = _settings.LaunchMode;
        var isJoin = mode == LaunchMode.JoinMultiplayer;
        var isHosting = IsHostingMode(mode);
        var usesStartMap = mode == LaunchMode.Singleplayer || isHosting;
        var usesDesktopVideo = mode != LaunchMode.HostDedicatedServer && !_settings.EnableVr;

        SetVisible(_serverLabel, isJoin);
        SetVisible(_serverControl, isJoin);
        SetVisible(_startMapLabel, usesStartMap);
        SetVisible(_startMap, usesStartMap);
        SetVisible(_maxPlayersLabel, isHosting);
        SetVisible(_maxPlayers, isHosting);
        SetVisible(_networkingLabel, isHosting);
        SetVisible(_networkingControl, isHosting);
        SetVisible(_hostOptionsLabel, isHosting);
        SetVisible(_hostOptionsControl, isHosting);
        SetVisible(_desktopVideoLabel, usesDesktopVideo);
        SetVisible(_desktopVideoControl, usesDesktopVideo);
    }

    private static bool IsHostingMode(LaunchMode mode)
    {
        return mode is LaunchMode.HostListenServer or LaunchMode.HostDedicatedServer;
    }

    private static void SetVisible(Control? control, bool isVisible)
    {
        if (control is not null)
        {
            control.IsVisible = isVisible;
        }
    }

    private static TextBlock AddRow(Grid grid, int row, string label, Control control)
    {
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var labelBlock = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 130,
            Margin = new Avalonia.Thickness(0, 0, 12, 8)
        };
        control.Margin = new Avalonia.Thickness(0, 0, 0, 8);
        Grid.SetRow(labelBlock, row);
        Grid.SetColumn(labelBlock, 0);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        grid.Children.Add(labelBlock);
        grid.Children.Add(control);
        return labelBlock;
    }

    private static Control Section(string? title, Control content)
    {
        var stack = new StackPanel { Spacing = 8 };
        if (!string.IsNullOrWhiteSpace(title))
        {
            stack.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold });
        }

        stack.Children.Add(content);
        return stack;
    }

    private static StackPanel BuildHorizontal(params Control[] controls)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var control in controls)
        {
            if (control is TextBox textBox)
            {
                textBox.MinWidth = 180;
            }
            else if (control is ComboBox comboBox)
            {
                comboBox.MinWidth = 240;
            }

            panel.Children.Add(control);
        }

        return panel;
    }

    private static WrapPanel BuildWrap(params Control[] controls)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var control in controls)
        {
            control.Margin = new Avalonia.Thickness(0, 0, 12, 6);
            panel.Children.Add(control);
        }

        return panel;
    }

    private static Button Button(string content, EventHandler<Avalonia.Interactivity.RoutedEventArgs> handler)
    {
        var button = new Button { Content = content };
        button.Click += handler;
        return button;
    }

    private void WireControlChanged(params Control[] controls)
    {
        foreach (var control in controls)
        {
            switch (control)
            {
                case TextBox textBox:
                    textBox.TextChanged += (_, _) => HandleControlsChanged();
                    break;
                case ComboBox comboBox:
                    comboBox.SelectionChanged += (_, _) => HandleControlsChanged();
                    break;
                case CheckBox checkBox:
                    checkBox.IsCheckedChanged += (_, _) => HandleControlsChanged();
                    break;
            }
        }
    }

    private static bool SamePath(string left, string right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
    }

    private static EngineOption PickDefaultEngine(IReadOnlyList<EngineOption> engines, bool vrEnabled)
    {
        if (OperatingSystem.IsWindows())
        {
            return engines.FirstOrDefault(engine => engine.IsWindowsExecutable && (!vrEnabled || engine.LooksVrCapable)) ??
                engines.FirstOrDefault(engine => engine.IsWindowsExecutable) ??
                engines[0];
        }

        return engines.FirstOrDefault(engine => !engine.IsWindowsExecutable && (!vrEnabled || engine.Name.Equals("quakespasm-openvr", StringComparison.OrdinalIgnoreCase))) ??
            engines.FirstOrDefault(engine => !engine.IsWindowsExecutable && engine.LooksVrCapable) ??
            engines.FirstOrDefault(engine => !engine.IsWindowsExecutable) ??
            engines[0];
    }

    private sealed record LaunchModeItem(LaunchMode Mode, string Name)
    {
        public override string ToString()
        {
            return Name;
        }
    }
}
