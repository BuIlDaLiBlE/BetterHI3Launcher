using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace BetterHI3Launcher.Utility;

internal interface IGameDownloader
{
    event EventHandler<DownloadProgressChangedEventArgs> DownloadProgressChanged;

    ValueTask InitializeAsync(CancellationToken token = default);
}

[StructLayout(LayoutKind.Sequential)]
public readonly struct DownloadProgressChangedEventArgs
{
    public readonly long TotalBytes;
    public readonly long DownloadedBytes;
    public readonly long CurrentRead;
    public readonly TimeSpan ElapsedTime;

    public readonly int TotalCount;
    public readonly int DownloadedCount;
}