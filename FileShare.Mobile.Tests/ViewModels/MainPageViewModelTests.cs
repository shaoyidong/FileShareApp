using Moq;
using Xunit;
using FileShare.Mobile.ViewModels;
using FileShare.Presentation;
using FileShare.Core.Services;
using FileShare.Core.Models;
using FileShare.Mobile.Services;
using Microsoft.Maui.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace FileShare.Mobile.Tests.ViewModels
{
    public class MainPageViewModelTests : IDisposable
    {
        private readonly SynchronizationContext? _previousContext;
        private readonly Mock<IFileShareServiceManager> _mockServiceManager;
        private readonly Mock<IAlertService> _mockAlertService;
        private readonly Mock<IFileTransferForegroundService> _mockForegroundService;
        private readonly Mock<IPickerService> _mockFilePickerService;
        private readonly Mock<IAppManagementService> _mockAppManagementService;
        private readonly Mock<IAppSettingsService> _mockSettingsService;
        private readonly Mock<IPermissionService> _mockPermissionService;
        private readonly ExternalShareCoordinator _shareCoordinator;
        private readonly MainPageViewModel _viewModel;

        public MainPageViewModelTests()
        {
            // 使用同步执行的 SynchronizationContext：RunOnUiThread 内联执行，
            // 测试无需 Thread.Sleep / 固定延迟等待 UI 投递。
            _previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new InlineSynchronizationContext());

            _mockServiceManager = new Mock<IFileShareServiceManager>();
            _mockAlertService = new Mock<IAlertService>();
            _mockForegroundService = new Mock<IFileTransferForegroundService>();
            _mockFilePickerService = new Mock<IPickerService>();
            _mockAppManagementService = new Mock<IAppManagementService>();
            _mockSettingsService = new Mock<IAppSettingsService>();
            _mockSettingsService.SetupGet(s => s.Current).Returns(new AppSettings());
            _mockPermissionService = new Mock<IPermissionService>();
            _shareCoordinator = new ExternalShareCoordinator();

            _mockServiceManager.Setup(m => m.GetLocalDeviceInfo())
                .Returns(new Core.Models.DeviceInfo
                {
                    DeviceId = "test-device-id",
                    DeviceName = "Test Device",
                    DeviceType = Core.Models.DeviceType.Mobile,
                    Port = 5237,
                    IpAddress = "127.0.0.1"
                });

            _mockForegroundService.Setup(f => f.StartServiceAsync())
                .Returns(Task.CompletedTask);
            _mockForegroundService.Setup(f => f.StopService())
                .Verifiable();

            _mockServiceManager.Setup(m => m.StartServicesAsync())
                .Returns(Task.CompletedTask);

            _viewModel = new MainPageViewModel(
                _mockServiceManager.Object,
                _mockForegroundService.Object,
                _mockAlertService.Object,
                _mockFilePickerService.Object,
                _mockSettingsService.Object,
                _mockAppManagementService.Object,
                NullLoggerFactory.Instance,
                permissionService: _mockPermissionService.Object,
                shareCoordinator: _shareCoordinator);
        }

        public void Dispose()
        {
            SynchronizationContext.SetSynchronizationContext(_previousContext);
        }

        [Fact]
        public void Constructor_Initializes_Properties()
        {
            Assert.NotNull(_viewModel.DeviceList.Devices);
            Assert.NotNull(_viewModel.TransferList.TransferTasks);
            Assert.NotNull(_viewModel.TransferList.SentTransferTasks);
            Assert.NotNull(_viewModel.TransferList.ReceivedTransferTasks);
            Assert.NotNull(_viewModel.DeviceList.RefreshDevicesCommand);
            Assert.NotNull(_viewModel.Sender.SendFileCommand);
            Assert.Equal("准备就绪", _viewModel.StatusMessage);
            Assert.False(_viewModel.DeviceList.IsScanning);
        }

        [Fact]
        public async Task RefreshDevicesAsync_Updates_StatusMessage()
        {
            var initialStatus = _viewModel.StatusMessage;

            _viewModel.DeviceList.RefreshDevicesCommand.Execute(null);

            await WaitUntilAsync(() => _viewModel.StatusMessage == "扫描完成");
            Assert.NotEqual(initialStatus, _viewModel.StatusMessage);
            _mockServiceManager.Verify(m => m.RefreshDevicesAsync(), Times.Once);
        }

        [Fact]
        public async Task SendFileAsync_No_Device_Selected_Shows_Error_Message()
        {
            var toastShown = false;
            _mockAlertService
                .Setup(a => a.DisplayToastAsync("请先选择目标设备", It.IsAny<double>()))
                .Callback(() => toastShown = true)
                .Returns(Task.CompletedTask);
            _viewModel.DeviceList.SelectedDevice = null;

            _viewModel.Sender.SendFileCommand.Execute(null);

            await WaitUntilAsync(() => toastShown);
            _mockAlertService.Verify(a => a.DisplayToastAsync("请先选择目标设备", It.IsAny<double>()), Times.Once);
        }

        [Fact]
        public void OnDeviceDiscovered_Adds_Remote_Device()
        {
            var remoteDevice = new Core.Models.DeviceInfo
            {
                DeviceId = "remote-device-1",
                DeviceName = "Remote Device 1",
                DeviceType = Core.Models.DeviceType.Mobile,
                Port = 5237,
                IpAddress = "192.168.1.100",
                LastSeen = DateTime.Now
            };

            _mockServiceManager.Raise(m => m.OnDeviceDiscovered += null, remoteDevice);

            Assert.Contains(_viewModel.DeviceList.Devices, d => d.DeviceId == "remote-device-1");
        }

        [Fact]
        public void OnTransferRequestSendAndReceive_Adds_Transfer_Task()
        {
            var transferInfo = new FileTransferInfo
            {
                TransferId = "test-transfer-1",
                FileName = "test.txt",
                FileSize = 1024,
                TransferredSize = 0,
                Status = TransferStatus.Pending,
                SenderId = "test-device-id",
                ReceiverId = "remote-device-1",
            };

            _mockServiceManager.Raise(m => m.OnTransferRequestSendAndReceive += null, transferInfo);

            Assert.Single(_viewModel.TransferList.TransferTasks);
            Assert.Single(_viewModel.TransferList.SentTransferTasks);
            Assert.Empty(_viewModel.TransferList.ReceivedTransferTasks);
            Assert.Equal("test-transfer-1", _viewModel.TransferList.TransferTasks[0].TransferId);
        }

        [Fact]
        public void OnTransferProgressUpdated_Updates_Transfer_Task()
        {
            var initialTransferInfo = new FileTransferInfo
            {
                TransferId = "test-transfer-1",
                FileName = "test.txt",
                FileSize = 1024,
                TransferredSize = 0,
                Status = TransferStatus.Pending,
                SenderId = "test-device-id",
                ReceiverId = "remote-device-1",
            };

            var updatedTransferInfo = new FileTransferInfo
            {
                TransferId = "test-transfer-1",
                FileName = "test.txt",
                FileSize = 1024,
                TransferredSize = 512,
                Status = TransferStatus.Transferring,
                SenderId = "test-device-id",
                ReceiverId = "remote-device-1",
            };

            _mockServiceManager.Raise(m => m.OnTransferRequestSendAndReceive += null, initialTransferInfo);
            _mockServiceManager.Raise(m => m.OnTransferProgressUpdated += null, updatedTransferInfo);

            Assert.Single(_viewModel.TransferList.TransferTasks);
            var transferTask = _viewModel.TransferList.TransferTasks[0];
            Assert.Equal(TransferStatus.Transferring, transferTask.Status);
            Assert.Equal(512, transferTask.TransferredSize);
            Assert.Equal(50, transferTask.ProgressPercentage);
        }

        [Fact]
        public void OnTransferCompleted_Updates_Transfer_Task_Status()
        {
            var initialTransferInfo = new FileTransferInfo
            {
                TransferId = "test-transfer-1",
                FileName = "test.txt",
                FileSize = 1024,
                TransferredSize = 0,
                Status = TransferStatus.Pending,
                SenderId = "test-device-id",
                ReceiverId = "remote-device-1",
            };

            var completedTransferInfo = new FileTransferInfo
            {
                TransferId = "test-transfer-1",
                FileName = "test.txt",
                FileSize = 1024,
                TransferredSize = 1024,
                Status = TransferStatus.Completed,
                SenderId = "test-device-id",
                ReceiverId = "remote-device-1",
            };

            _mockServiceManager.Raise(m => m.OnTransferRequestSendAndReceive += null, initialTransferInfo);
#pragma warning disable CS8625 // Moq 触发事件要求使用 `+= null` 模式
            _mockServiceManager.Raise(m => m.OnTransferCompleted += null, completedTransferInfo, (string?)null);
#pragma warning restore CS8625

            Assert.Single(_viewModel.TransferList.TransferTasks);
            var transferTask = _viewModel.TransferList.TransferTasks[0];
            Assert.Equal(TransferStatus.Completed, transferTask.Status);
            Assert.Equal(1024, transferTask.TransferredSize);
            Assert.Equal(100, transferTask.ProgressPercentage);
            Assert.Equal("文件传输完成: test.txt", _viewModel.StatusMessage);
        }

        [Fact]
        public void RejectTransfer_Calls_ServiceManager_HandleTransferRequest()
        {
            var transferViewModel = new FileTransferViewModel
            {
                TransferId = "test-transfer-1",
                FileName = "test.txt",
                Status = TransferStatus.Pending
            };

            _viewModel.TransferList.RejectTransferCommand.Execute(transferViewModel);

            _mockServiceManager.Verify(m => m.HandleTransferRequest("test-transfer-1", false, null), Times.Once);
        }

        [Fact]
        public async Task RemoveTransfer_For_Pending_Status_Cancels_Transfer()
        {
            var transferViewModel = new FileTransferViewModel
            {
                TransferId = "test-transfer-1",
                FileName = "test.txt",
                Status = TransferStatus.Pending,
                SenderId = "test-device-id"
            };
            _viewModel.TransferList.TransferTasks.Add(transferViewModel);
            _viewModel.TransferList.SentTransferTasks.Add(transferViewModel);

            _viewModel.TransferList.RemoveTransferCommand.Execute(transferViewModel);

            await WaitUntilAsync(() => _viewModel.TransferList.TransferTasks.Count == 0 && _viewModel.TransferList.SentTransferTasks.Count == 0);
            _mockServiceManager.Verify(m => m.CancelTransfer("test-transfer-1"), Times.Once);
        }

        [Fact]
        public async Task RemoveTransfer_For_Transferring_Status_User_Confirms_Cancels_Transfer()
        {
            var transferViewModel = new FileTransferViewModel
            {
                TransferId = "test-transfer-1",
                FileName = "test.txt",
                Status = TransferStatus.Transferring,
                SenderId = "test-device-id"
            };
            _viewModel.TransferList.TransferTasks.Add(transferViewModel);
            _viewModel.TransferList.SentTransferTasks.Add(transferViewModel);

            _mockAlertService.Setup(a => a.DisplayAlertAsync("确认移除", "正在传输中，确定要移除吗？", "确定", "取消"))
                .ReturnsAsync(true);

            _viewModel.TransferList.RemoveTransferCommand.Execute(transferViewModel);

            await WaitUntilAsync(() => _viewModel.TransferList.TransferTasks.Count == 0 && _viewModel.TransferList.SentTransferTasks.Count == 0);
            _mockServiceManager.Verify(m => m.CancelTransfer("test-transfer-1"), Times.Once);
        }

        [Fact]
        public async Task RemoveTransfer_For_Completed_Status_Removes_From_List()
        {
            var transferViewModel = new FileTransferViewModel
            {
                TransferId = "test-transfer-1",
                FileName = "test.txt",
                Status = TransferStatus.Completed,
                SenderId = "test-device-id"
            };
            _viewModel.TransferList.TransferTasks.Add(transferViewModel);
            _viewModel.TransferList.SentTransferTasks.Add(transferViewModel);

            _viewModel.TransferList.RemoveTransferCommand.Execute(transferViewModel);

            await WaitUntilAsync(() => _viewModel.TransferList.TransferTasks.Count == 0 && _viewModel.TransferList.SentTransferTasks.Count == 0);
            _mockServiceManager.Verify(m => m.CancelTransfer(It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public void AcceptTransfer_Calls_ServiceManager_HandleTransferRequest()
        {
            var transferViewModel = new FileTransferViewModel
            {
                TransferId = "test-transfer-1",
                FileName = "test.txt",
                Status = TransferStatus.Pending
            };

            _viewModel.TransferList.AcceptTransferCommand.Execute(transferViewModel);

            _mockServiceManager.Verify(m => m.HandleTransferRequest("test-transfer-1", true, It.IsAny<string?>()), Times.Once);
        }

        [Fact]
        public void Dispose_Stops_Services()
        {
            _viewModel.Dispose();

            _mockServiceManager.Verify(m => m.Dispose(), Times.Once);
            _mockForegroundService.Verify(f => f.StopService(), Times.Once);
        }

        [Fact]
        public async Task SendFileCommand_With_Device_Selected_Sends_File()
        {
            var selectedDevice = new Core.Models.DeviceInfo
            {
                DeviceId = "remote-device-1",
                DeviceName = "Remote Device",
                DeviceType = Core.Models.DeviceType.Mobile,
                Port = 5237,
                IpAddress = "192.168.1.100"
            };
            _viewModel.DeviceList.SelectedDevice = selectedDevice;

            var filePath = "C:\\test\\file.txt";
            var fileResult = new FileResult(filePath);
            _mockFilePickerService.Setup(f => f.PickFileAsync(It.Is<PickOptions>(opt =>
                opt.PickerTitle == "选择要发送的文件")))
                .ReturnsAsync(fileResult);

            var sent = false;
            _mockServiceManager.Setup(m => m.SendFileAsync(filePath, selectedDevice))
                .Callback(() => sent = true)
                .ReturnsAsync(true);

            _viewModel.Sender.SendFileCommand.Execute(null);

            await WaitUntilAsync(() => sent);
            _mockForegroundService.Verify(f => f.StartServiceAsync(), Times.Once);
            _mockFilePickerService.Verify(f => f.PickFileAsync(It.Is<PickOptions>(opt =>
                opt.PickerTitle == "选择要发送的文件")), Times.Once);
            _mockServiceManager.Verify(m => m.SendFileAsync(filePath, selectedDevice), Times.Once);
        }

        [Fact]
        public async Task SendFileCommand_With_Device_Selected_But_No_File_Selected()
        {
            var selectedDevice = new Core.Models.DeviceInfo
            {
                DeviceId = "remote-device-1",
                DeviceName = "Remote Device",
                DeviceType = Core.Models.DeviceType.Mobile,
                Port = 5237,
                IpAddress = "192.168.1.100"
            };
            _viewModel.DeviceList.SelectedDevice = selectedDevice;

            _mockFilePickerService.Setup(f => f.PickFileAsync(It.Is<PickOptions>(opt =>
                opt.PickerTitle == "选择要发送的文件")))
                .ReturnsAsync((FileResult?)null);

            var stopped = false;
            _mockForegroundService.Setup(f => f.StopService())
                .Callback(() => stopped = true);

            _viewModel.Sender.SendFileCommand.Execute(null);

            await WaitUntilAsync(() => stopped);
            _mockForegroundService.Verify(f => f.StartServiceAsync(), Times.Once);
            _mockFilePickerService.Verify(f => f.PickFileAsync(It.Is<PickOptions>(opt =>
                opt.PickerTitle == "选择要发送的文件")), Times.Once);
            _mockForegroundService.Verify(f => f.StopService(), Times.Once);
        }

        [Fact]
        public async Task EnsureStorageAccessAsync_WhenPermissionGranted_DoesNotPrompt()
        {
            _mockPermissionService.SetupGet(p => p.SupportsAllFilesAccess).Returns(true);
            _mockPermissionService.SetupGet(p => p.IsAllFilesAccessGranted).Returns(true);

            await _viewModel.EnsureStorageAccessAsync();

            _mockAlertService.Verify(
                a => a.DisplayAlertAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
                Times.Never);
            _mockPermissionService.Verify(p => p.RequestAllFilesAccessAsync(), Times.Never);
        }

        [Fact]
        public async Task EnsureStorageAccessAsync_WhenPlatformUnsupported_DoesNotPrompt()
        {
            _mockPermissionService.SetupGet(p => p.SupportsAllFilesAccess).Returns(false);
            _mockPermissionService.SetupGet(p => p.IsAllFilesAccessGranted).Returns(false);

            await _viewModel.EnsureStorageAccessAsync();

            _mockAlertService.Verify(
                a => a.DisplayAlertAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
                Times.Never);
            _mockPermissionService.Verify(p => p.RequestAllFilesAccessAsync(), Times.Never);
        }

        [Fact]
        public async Task PendingShare_TappingDevice_SendsFileDirectly_AndClearsBanner()
        {
            var tempFile = Path.Combine(Path.GetTempPath(), $"fs-share-{Guid.NewGuid():N}.txt");
            await File.WriteAllTextAsync(tempFile, "hello", TestContext.Current.CancellationToken);
            try
            {
                var device = new Core.Models.DeviceInfo
                {
                    DeviceId = "remote-device-1",
                    DeviceName = "Remote Device",
                    DeviceType = Core.Models.DeviceType.Mobile,
                    Port = 5237,
                    IpAddress = "192.168.1.100"
                };
                var sent = false;
                _mockServiceManager.Setup(m => m.SendFileAsync(tempFile, device))
                    .Callback(() => sent = true)
                    .ReturnsAsync(true);

                _shareCoordinator.Set(new PendingShare
                {
                    Files = new[] { new PendingShareFile(tempFile, "photo.txt", 5) }
                });

                Assert.True(_viewModel.HasPendingShare);
                Assert.Equal("待发送 1 个文件", _viewModel.PendingShareHeader);
                Assert.Equal("photo.txt", _viewModel.PendingShareSummary);

                await _viewModel.ShowDeviceActionsAsync(device);

                Assert.True(sent);
                Assert.False(_viewModel.HasPendingShare);
                _mockServiceManager.Verify(m => m.SendFileAsync(tempFile, device), Times.Once);
                _mockAlertService.Verify(
                    a => a.DisplayActionSheetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string[]>()),
                    Times.Never);
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        [Fact]
        public async Task PendingShare_Text_TappingDevice_SendsTextMessage()
        {
            var device = new Core.Models.DeviceInfo
            {
                DeviceId = "remote-device-1",
                DeviceName = "Remote Device",
                DeviceType = Core.Models.DeviceType.Mobile,
                Port = 5237,
                IpAddress = "192.168.1.100"
            };
            _mockServiceManager.Setup(m => m.SendTextMessageAsync("hello", device)).ReturnsAsync(true);

            _shareCoordinator.Set(new PendingShare { Text = "hello" });

            Assert.True(_viewModel.HasPendingShare);
            Assert.Equal("待发送文本", _viewModel.PendingShareHeader);

            await _viewModel.ShowDeviceActionsAsync(device);

            Assert.False(_viewModel.HasPendingShare);
            _mockServiceManager.Verify(m => m.SendTextMessageAsync("hello", device), Times.Once);
        }

        [Fact]
        public void CancelPendingShare_ClearsPendingAndBanner()
        {
            _shareCoordinator.Set(new PendingShare { Text = "hello" });
            Assert.True(_viewModel.HasPendingShare);

            _viewModel.CancelPendingShareCommand.Execute(null);

            Assert.False(_viewModel.HasPendingShare);
            Assert.Null(_shareCoordinator.Current);
            _mockServiceManager.Verify(
                m => m.SendTextMessageAsync(It.IsAny<string>(), It.IsAny<Core.Models.DeviceInfo>()),
                Times.Never);
        }

        private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 2000)
        {
            var deadline = Environment.TickCount64 + timeoutMs;
            while (!condition())
            {
                if (Environment.TickCount64 > deadline)
                {
                    Assert.Fail("条件在超时时间内未满足");
                }

                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
        }

        private sealed class InlineSynchronizationContext : SynchronizationContext
        {
            public override void Post(SendOrPostCallback d, object? state) => d(state);
        }
    }
}
