using System;
using System.Collections.Generic;
using FileShare.Core.Models;
using FileShare.LocalSend;
using FileShare.Presentation.ViewModels;

namespace FileShare.Presentation.Abstractions;

/// <summary>
/// 设备列表对发送入口 / 传输列表暴露的最小只读能力，避免它们直接依赖各端 <c>DeviceListViewModel</c> 类型。
/// </summary>
public interface IDeviceListContext
{
    DeviceInfo? SelectedDevice { get; }

    DeviceItemViewModelBase? SelectedItem { get; set; }

    IReadOnlyList<DeviceItemViewModelBase> Devices { get; }

    LocalSendPeer? SelectedLocalSendPeer { get; }

    DeviceInfo? FindDevice(string deviceId);

    string GetDeviceName(string deviceId, string? declaredName = null);

    bool TryGetLocalSendPeer(string deviceId, out LocalSendPeer peer);
}
