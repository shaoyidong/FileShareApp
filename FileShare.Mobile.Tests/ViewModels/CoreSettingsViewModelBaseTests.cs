using System;
using System.Threading.Tasks;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.LocalSend;
using FileShare.Presentation.Services;
using FileShare.Presentation.ViewModels;
using Moq;
using Xunit;

namespace FileShare.Mobile.Tests.ViewModels;

public partial class CoreSettingsViewModelBaseTests
{
    private sealed class FakeSettingsService : IAppSettingsService
    {
        public AppSettings Current { get; } = new();
        public string SettingsFilePath => string.Empty;
        public event EventHandler? Changed;

        public void Update(Action<AppSettings> mutate)
        {
            mutate(Current);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Save()
        {
        }

        public bool Reload() => true;
    }

    private sealed partial class TestSettingsViewModel : CoreSettingsViewModelBase
    {
        public bool CustomSaveDirectorySupported { get; set; } = true;
        public int SaveDirectoryChangedCount { get; private set; }
        public int TrustedDevicesClearedCount { get; private set; }

        protected override bool SupportsCustomSaveDirectory => CustomSaveDirectorySupported;

        public TestSettingsViewModel(
            IAppSettingsService settingsService,
            IFileShareServiceManager serviceManager,
            ILocalSendInteropHost? localSendHost,
            IMessageBoxService? messageBoxService)
            : base(settingsService, serviceManager, localSendHost, messageBoxService)
        {
        }

        public void Load() => LoadCoreSettings();

        public string? SaveValidated()
        {
            var error = ValidateDeviceName()
                ?? ValidateParallelTransfers(out _)
                ?? ValidateLocalSendPort(out _);
            if (error is not null)
            {
                return error;
            }

            ValidateParallelTransfers(out var parallelism);
            ValidateLocalSendPort(out var port);
            SaveCoreSettings(parallelism, port);
            return null;
        }

        public void ApplyLocalSend() => ApplyLocalSendHost();

        public string? ValidateParallelOnly() => ValidateParallelTransfers(out _);

        public string? ValidateDeviceNameOnly() => ValidateDeviceName();

        protected override void OnSaveDirectoryChangedCore(string value) => SaveDirectoryChangedCount++;

        protected override Task OnTrustedDevicesClearedAsync()
        {
            TrustedDevicesClearedCount++;
            return Task.CompletedTask;
        }
    }

    private readonly FakeSettingsService _settings = new();
    private readonly Mock<IFileShareServiceManager> _manager = new();
    private readonly Mock<ILocalSendInteropHost> _localSendHost = new();
    private readonly Mock<IMessageBoxService> _messageBox = new();

    private TestSettingsViewModel CreateVm()
    {
        _localSendHost.Setup(h => h.Apply());
        return new TestSettingsViewModel(_settings, _manager.Object, _localSendHost.Object, _messageBox.Object);
    }

    [Fact]
    public void LoadAndSave_SharedFields_MapsToAppSettings()
    {
        _settings.Current.DeviceName = "Old";
        _settings.Current.TlsEnabled = true;
        _settings.Current.SaveDirectory = "/old";
        _settings.Current.ConflictPolicy = FileNameConflictPolicy.Rename;
        _settings.Current.EnableMdns = true;
        _settings.Current.EnableMulticast = true;
        _settings.Current.EnableBroadcast = true;
        _settings.Current.ParallelTransfers = 2;
        _settings.Current.LocalSendEnabled = false;
        _settings.Current.LocalSendPort = 53317;

        var vm = CreateVm();
        vm.Load();

        Assert.Equal("Old", vm.DeviceName);
        Assert.True(vm.TlsEnabled);
        Assert.Equal("/old", vm.SaveDirectory);
        Assert.False(vm.OverwriteExisting);
        Assert.Equal("2", vm.ParallelTransfersText);
        Assert.Equal("53317", vm.LocalSendPortText);

        vm.DeviceName = " New Name ";
        vm.TlsEnabled = false;
        vm.SaveDirectory = " /new ";
        vm.OverwriteExisting = true;
        vm.EnableMdns = false;
        vm.EnableMulticast = false;
        vm.EnableBroadcast = false;
        vm.ParallelTransfersText = "3";
        vm.LocalSendEnabled = true;
        vm.LocalSendPortText = "53318";

        Assert.Null(vm.SaveValidated());
        vm.ApplyLocalSend();

        Assert.Equal("New Name", _settings.Current.DeviceName);
        Assert.False(_settings.Current.TlsEnabled);
        Assert.Equal("/new", _settings.Current.SaveDirectory);
        Assert.Equal(FileNameConflictPolicy.Overwrite, _settings.Current.ConflictPolicy);
        Assert.False(_settings.Current.EnableMdns);
        Assert.False(_settings.Current.EnableMulticast);
        Assert.False(_settings.Current.EnableBroadcast);
        Assert.Equal(3, _settings.Current.ParallelTransfers);
        Assert.True(_settings.Current.LocalSendEnabled);
        Assert.Equal(53318, _settings.Current.LocalSendPort);
        _localSendHost.Verify(h => h.Apply(), Times.Once);
    }

    [Fact]
    public void WhenCustomSaveDirectoryUnsupported_SaveDirectoryIsCleared()
    {
        _settings.Current.SaveDirectory = "/old";
        var vm = CreateVm();
        vm.CustomSaveDirectorySupported = false;
        vm.Load();

        Assert.Equal(string.Empty, vm.SaveDirectory);

        Assert.Null(vm.SaveValidated());
        Assert.Null(_settings.Current.SaveDirectory);
    }

    [Fact]
    public void Validation_RejectsEmptyNameAndOutOfRangeValues()
    {
        var vm = CreateVm();
        vm.Load();

        vm.DeviceName = " ";
        Assert.NotNull(vm.ValidateDeviceNameOnly());

        vm.DeviceName = "Tablet";
        vm.ParallelTransfersText = "5";
        Assert.NotNull(vm.ValidateParallelOnly());

        vm.ParallelTransfersText = "2";
        vm.LocalSendPortText = "80";
        Assert.NotNull(vm.SaveValidated());
    }

    [Fact]
    public async Task ClearTrustedDevices_ConfirmsThenClearsAndInvokesHook()
    {
        _messageBox
            .Setup(m => m.ShowConfirmationAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<MessageBoxIcon>(),
                It.IsAny<string?>(),
                It.IsAny<string?>()))
            .ReturnsAsync(true);

        var vm = CreateVm();
        var command = (CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)vm.ClearTrustedDevicesCommand;
        await command.ExecuteAsync(null);

        _manager.Verify(m => m.ClearTrustedDevices(), Times.Once);
        Assert.Equal(1, vm.TrustedDevicesClearedCount);
    }
}