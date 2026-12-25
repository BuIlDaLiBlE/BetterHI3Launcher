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
		private void FetchHYPGamePackageData()
		{
			string url = null;
			DynamicJson resource_info = OnlineVersionInfo["game_info"]["mirror"]["mihoyo"]["resource_info"];

			switch (Server)
			{
				case HI3Server.GLB:
					url = resource_info["global"];
					break;
				case HI3Server.SEA:
					url = resource_info["os"];
					break;
				case HI3Server.CN:
					url = resource_info["cn"];
					break;
				case HI3Server.TW:
					url = resource_info["tw"];
					break;
				case HI3Server.KR:
					url = resource_info["kr"];
					break;
				case HI3Server.JP:
					url = resource_info["jp"];
					break;
			}

			FetchSophonMetadata(url);
		}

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