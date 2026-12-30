using FileShare.Core.Models;
using FileShare.Presentation;
using FileShare.Presentation.ViewModels;

namespace FileShare.Desktop.ViewModels;

/// <inheritdoc cref="DeviceItemViewModelBase" />
public sealed class DeviceItemViewModel : DeviceItemViewModelBase
{
    public DeviceItemViewModel(DeviceInfo device, bool isFavorite = false, bool isLocalSend = false)
        : base(device, isFavorite, isLocalSend)
    {
    }
}
