using System;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

namespace FileShare.Presentation.Helpers;

/// <summary>
/// 视图模型对外统一暴露 <see cref="ICommand"/>；代码后置或测试需要等待异步命令完成时使用此扩展，
/// 不把实现类型 <see cref="IAsyncRelayCommand"/> 泄漏到公共属性契约中。
/// </summary>
public static class CommandExtensions
{
    public static Task ExecuteAsync(this ICommand command, object? parameter = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command is IAsyncRelayCommand asyncCommand)
        {
            return asyncCommand.ExecuteAsync(parameter);
        }

        command.Execute(parameter);
        return Task.CompletedTask;
    }
}