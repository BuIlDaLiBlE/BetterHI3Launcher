using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using BetterHI3Launcher.Config;
using BetterHI3Launcher.Utility.Json;

namespace BetterHI3Launcher
{
	public partial class MainWindow
	{
		private FileMetadata FetchFileMetadata(string url)
		{
			if(string.IsNullOrEmpty(url))
			{
				throw new ArgumentNullException();
			}

			try
			{
				using HttpResponseMessage webResponse = BpUtility.CreateWebRequest(url, HttpMethod.Head);
				webResponse.EnsureSuccessStatusCode();

				return new FileMetadata
				{
					DownloadUrl = url,
					ModifiedDate = webResponse.Content.Headers.LastModified ?? default,
					FileSize = webResponse.Content.Headers.ContentLength ?? 0,
					Title = BpUtility.GetFileNameFromUrl(url)
				};
			}
			catch(WebException ex)
			{
				Status = LauncherStatus.Error;
				Log($"Failed to fetch file metadata:\n{ex}", true, 1);
				Dispatcher.Invoke(() => {new DialogWindow(App.TextStrings["msgbox_net_error_title"], string.Format(App.TextStrings["msgbox_mirror_error_msg"], ex.Message)).ShowDialog();});
			}
			return null;
		}
	}
}
