using Android.App;
using Android.Runtime;

#pragma warning disable IDE0130 // 命名空间与文件夹结构不匹配
namespace FileShare.Mobile;
#pragma warning restore IDE0130 // 命名空间与文件夹结构不匹配

#if DEBUG
[Application(Debuggable = true)]
#else
[Application(Debuggable = false)]
#endif
public class MainApplication : MauiApplication
{
	public MainApplication(IntPtr handle, JniHandleOwnership ownership)
		: base(handle, ownership)
	{
	}

	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
