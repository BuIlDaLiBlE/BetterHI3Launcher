using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using BetterHI3Launcher.Config;
using BetterHI3Launcher.Utility;
using BetterHI3Launcher.Utility.Json;
using IniParser;
using IniParser.Model;
using Microsoft.Win32;
using SevenZip;
using JsonSerializerNew = System.Text.Json.JsonSerializer;

namespace BetterHI3Launcher
{
	public partial class MainWindow
	{
		private async void GameUpdateCheck(bool server_changed = false)
		{
			if(Status == LauncherStatus.Error)
			{
				return;
			}
			Log("Checking for game update...");
			Status = LauncherStatus.CheckingUpdates;
			LocalVersionInfo = null;
			await Task.Run(() =>
			{
				try
				{
					int game_needs_update;

					Dispatcher.Invoke(() => {PreloadGrid.Visibility = Visibility.Collapsed;});
					if(!App.Starting)
					{
						FetchOnlineVersionInfo();
					}

					if(App.LauncherRegKey.GetValue(RegistryVersionInfo) is byte[] registryLocalVersionInfoBytes)
					{
						LocalVersionInfo = JsonSerializerNew.Deserialize(registryLocalVersionInfoBytes, JsonParseContext.Default.LocalVersionInfo);
						GameInstallPath = LocalVersionInfo.GameInfo?.InstallPath ?? string.Empty;
						if(!string.IsNullOrEmpty(GameInstallPath) &&
						   Path.Combine(GameInstallPath, "config.ini") is var game_config_ini_file &&
						   File.Exists(game_config_ini_file))
						{
							var parser = new FileIniDataParser();
							parser.Parser.Configuration.AllowDuplicateKeys = true;
							parser.Parser.Configuration.AllowDuplicateSections = true;
							parser.Parser.Configuration.CaseInsensitive = true;
							parser.Parser.Configuration.OverrideDuplicateKeys = true;
							var data = parser.ReadFile(game_config_ini_file);
							if(data["General"]["game_version"] != null)
							{
								if(data["General"]["game_version"] == HYPGameSophonData["main"]["major"]["version"].ToString() && (LocalVersionInfo.GameInfo?.IsInstalled ?? false))
								{
									(LocalVersionInfo.GameInfo ??= new GameInfo()).IsInstalled = true;
								}
								(LocalVersionInfo.GameInfo ??= new GameInfo()).Version = new StructVersion(data["General"]["game_version"]);
							}
						}
						var local_game_version = new StructVersion(LocalVersionInfo.GameInfo?.Version.ToString() ?? "0.0.0");
						game_needs_update = GameVersionUpdateCheck(local_game_version);
						GameArchivePath = Path.Combine(GameInstallPath, GameArchiveName);
						GameExePath = Path.Combine(GameInstallPath, GameExeName);

						Log($"Game version: {local_game_version}");
						Log($"Game directory: {GameInstallPath}");
						if(string.IsNullOrEmpty(GameInstallPath) || new DirectoryInfo(GameInstallPath).Parent == null)
						{
							Log("Game directory is unsafe, resetting version info...", true, 2);
							ResetVersionInfo();
							GameUpdateCheck();
							return;
						}
						else if(game_needs_update != 0)
						{
							PatchDownload = false;
							Log("The game requires an update!");
							Status = LauncherStatus.UpdateAvailable;
						}
						else if(!(LocalVersionInfo.GameInfo?.IsInstalled ?? false))
						{
							DownloadPaused = true;
							Status = LauncherStatus.UpdateAvailable;
						}
						else
						{
							var process = Process.GetProcessesByName("BH3");
							if(process.Length > 0)
							{
								process[0].EnableRaisingEvents = true;
								process[0].Exited += new EventHandler((object s, EventArgs ea) => {OnGameExit();});
								if(PreloadDownload)
								{
									Dispatcher.Invoke(() =>
									{
										LaunchButton.Content = App.TextStrings["button_running"];
										LaunchButton.IsEnabled = false;
									});
								}
								else
								{
									Status = LauncherStatus.Running;
								}
							}
							else
							{
								Status = LauncherStatus.Ready;
								Dispatcher.Invoke(() => {LaunchButton.Content = App.TextStrings["button_launch"];});
							}
							Log("The game version is the latest");
						}
						if(Status == LauncherStatus.UpdateAvailable)
						{
							if(!(LocalVersionInfo.GameInfo?.IsInstalled ?? false))
							{
								DownloadPaused = true;
								Dispatcher.Invoke(() =>
								{
									LaunchButton.Content = App.TextStrings["button_resume"];
								});
							}
							else
							{
								Dispatcher.Invoke(() =>
								{
									LaunchButton.Content = App.TextStrings["button_update"];
								});
							}
						}
						else
						{
							Dispatcher.Invoke(() =>
							{
								if(SophonPreloadAvailable)
								{
									if(File.Exists(PreloadMarker()))
									{
										PreloadButton.Visibility = Visibility.Collapsed;
										PreloadCheckmark.Visibility = Visibility.Visible;
										PreloadCircle.Visibility = Visibility.Visible;
										PreloadCircleProgressBar.Visibility = Visibility.Visible;
										PreloadCircleProgressBar.Value = 100;
										PreloadBottomText.Text = App.TextStrings["label_done"];
									}
									else
									{
										PreloadButton.Visibility = Visibility.Visible;
										PreloadCheckmark.Visibility = Visibility.Collapsed;
										PreloadCircle.Visibility = Visibility.Collapsed;
										PreloadCircleProgressBar.Visibility = Visibility.Collapsed;
										PreloadCircleProgressBar.Value = 0;
										PreloadBottomText.Text = App.TextStrings["label_get_now"];
									}
									PreloadPauseButton.Visibility = Visibility.Collapsed;
									PreloadGrid.Visibility = Visibility.Visible;
								}
								else
								{
									PreloadGrid.Visibility = Visibility.Collapsed;
								}
							});
						}	
					}
					else
					{
						Log("Ready to install the game");
						if(server_changed)
						{
							FetchSophonMetadata();
						}
						DownloadPaused = false;
						Status = LauncherStatus.Ready;
						Dispatcher.Invoke(() =>
						{
							LaunchButton.Content = App.TextStrings["button_download"];
							ToggleContextMenuItems(false);
						});
					}
					if(server_changed)
					{
						DownloadBackgroundImage();
					}
					App.Starting = false;
				}
				catch(Exception ex)
				{
					Status = LauncherStatus.Error;
					Log($"Checking for game update failed:\n{ex}", true, 1);
					Dispatcher.Invoke(() =>
					{
						if(new DialogWindow(App.TextStrings["msgbox_update_check_error_title"], App.TextStrings["msgbox_update_check_error_msg"], DialogWindow.DialogType.Question).ShowDialog() == false)
						{
							Status = LauncherStatus.CheckingUpdates;
							ProgressText.Visibility = Visibility.Collapsed;
							ProgressBar.Visibility = Visibility.Collapsed;
							ServerDropdown.IsEnabled = true;
						}
						else
						{
							Status = LauncherStatus.Ready;
							GameUpdateCheck();
						}
					});
				}
			});
		}

		private int GameVersionUpdateCheck(StructVersion local_game_version)
		{
			if(LocalVersionInfo != null)
			{
				if(!App.Starting)
				{
					FetchSophonMetadata();
				}

				string online_game_version_str = HYPGameSophonData["main"]["major"]["version"].ToString();
				StructVersion online_game_version = new(online_game_version_str);
				if(local_game_version != online_game_version &&
				   local_game_version < online_game_version)
				{
					for(var i = 0; i < HYPGameSophonData["main"]["patches"].Node?.AsArray().Count; i++)
					{
						StructVersion onlineVersion = HYPGameSophonData["main"]["patches"][i]["version"];
						if(onlineVersion == local_game_version)
						{
							PatchDownloadInt = i;
							return 2;
						}
					}
					return 1;
				}
				else
				{
					return 0;
				}
			}
			else
			{
				return 0;
			}
		}

		private void DownloadBackgroundImage()
		{
			BackgroundImageDownloading = true;
			try
			{
				string url = null;
				switch(Server)
				{
					case HI3Server.GLB:
						string lang;
						switch(App.LauncherLanguage)
						{
							case "de":
								lang = "de-de";
								break;
							case "fr":
								lang = "fr-fr";
								break;
							case "zh-CN":
								lang = "zh-cn";
								break;
							default:
								lang = "en-us";
								break;
						}
						url = string.Format(OnlineVersionInfo["game_info"]["mirror"]["mihoyo"]["launcher_content"]["global"], lang);
						break;
					case HI3Server.SEA:
						switch(App.LauncherLanguage)
						{
							case "id":
								lang = "id-id";
								break;
							case "th":
								lang = "th-th";
								break;
							case "vn":
								lang = "vi-vn";
								break;
							case "zh-CN":
								lang = "zh-cn";
								break;
							default:
								lang = "en-us";
								break;
						}
						url = string.Format(OnlineVersionInfo["game_info"]["mirror"]["mihoyo"]["launcher_content"]["os"], lang);
						break;
					case HI3Server.CN:
						url = OnlineVersionInfo["game_info"]["mirror"]["mihoyo"]["launcher_content"]["cn"];
						break;
					case HI3Server.TW:
						url = OnlineVersionInfo["game_info"]["mirror"]["mihoyo"]["launcher_content"]["tw"];
						break;
					case HI3Server.KR:
						url = OnlineVersionInfo["game_info"]["mirror"]["mihoyo"]["launcher_content"]["kr"];
						break;
					case HI3Server.JP:
						url = OnlineVersionInfo["game_info"]["mirror"]["mihoyo"]["launcher_content"]["jp"];
						break;
				}
				Directory.CreateDirectory(App.LauncherBackgroundsPath);
				string background_image_url = null;
				string background_video_url = null;
				string background_theme_url = null;
				using(HttpResponseMessage web_response = BpUtility.CreateWebRequest(url, HttpMethod.Get, 30000))
				{
					using(Stream data = web_response.Content.ReadAsStreamAsync().Result)
					{
						DynamicJson json = DynamicJson.Parse(data);
						if(json["retcode"].ToInt() == 0)
						{
							if(json["data"] != default && json["data"]["game_info_list"] != default && json["data"]["game_info_list"].Node?.AsArray().Count > 0)
							{
								DynamicJson backgrounds = json["data"]["game_info_list"][0]["backgrounds"];
								if(backgrounds.Node?.AsArray().Count > 0)
								{
									DynamicJson background_info = backgrounds[0];
									background_image_url = background_info["background"].IsObject ? (string)background_info["background"]["url"] : null;
									background_video_url = background_info["video"].IsObject ? (string)background_info["video"]["url"] : null;
									background_theme_url = background_info["theme"].IsObject ? (string)background_info["theme"]["url"] : null;
								}
								else
								{
									Log("Background image info is missing!", true, 2);
									return;
								}
							}
							else
							{
								Log("Background image info is missing!", true, 2);
								return;
							}
						}
						else
						{
							Log($"Failed to fetch background image info: {json["message"]}", true, 2);
							return;
						}
					}
				}
				try
				{
					foreach(var file in Directory.GetFiles(App.LauncherDataPath, "*.png"))
					{
						File.Move(file, Path.Combine(App.LauncherBackgroundsPath, Path.GetFileName(file)));
					}
				}catch{}
				string background_image_path = null;
				officialBackgroundImageUrl = background_image_url;
				if(!string.IsNullOrEmpty(background_image_url))
				{
					if(!App.AnimatedBackground)
					{
						background_image_path = DownloadBackgroundFile(background_image_url, "background image");
					}
					else
					{
						string cached_image_path = GetBackgroundFilePath(background_image_url);
						if(File.Exists(cached_image_path) && string.Equals(BpUtility.CalculateMD5(cached_image_path), GetBackgroundFileMd5(background_image_url), StringComparison.OrdinalIgnoreCase))
						{
							background_image_path = cached_image_path;
						}
					}
				}
				string background_video_path = DownloadBackgroundFile(background_video_url, "background video");
				string background_theme_path = DownloadBackgroundFile(background_theme_url, "background theme");
				Dispatcher.BeginInvoke(new Action(() =>
				{
					officialBackgroundImagePath = !string.IsNullOrEmpty(background_image_path) && File.Exists(background_image_path) ? background_image_path : null;
					if(officialBackgroundImagePath != null)
					{
						Resources["BackgroundImage"] = new BitmapImage(new Uri(officialBackgroundImagePath));
					}
					officialBackgroundVideoPath = !string.IsNullOrEmpty(background_video_path) && File.Exists(background_video_path) ? background_video_path : null;
					officialBackgroundThemePath = !string.IsNullOrEmpty(background_theme_path) && File.Exists(background_theme_path) ? background_theme_path : null;
					if(officialBackgroundThemePath != null)
					{
						Resources["BackgroundThemeImage"] = new BitmapImage(new Uri(officialBackgroundThemePath));
					}
					ApplyOfficialBackground();
				}));
			}
			catch(Exception ex)
			{
				Log($"Failed to download background image: {ex.Message}", true, 2);
			}
			finally
			{
				BackgroundImageDownloading = false;
			}
		}

		private string GetBackgroundFilePath(string url)
		{
			return Path.Combine(App.LauncherBackgroundsPath, BpUtility.GetFileNameFromUrl(url));
		}

		private string GetBackgroundFileMd5(string url)
		{
			return BpUtility.GetFileNameFromUrl(url).Split('_')[0].ToUpper();
		}

		private string DownloadBackgroundFile(string url, string description)
		{
			if(string.IsNullOrEmpty(url))
			{
				return null;
			}
			string path = GetBackgroundFilePath(url);
			string expected_md5 = GetBackgroundFileMd5(url);
			bool Validate()
			{
				if(File.Exists(path))
				{
					string actual_md5 = BpUtility.CalculateMD5(path);
					if(actual_md5 != expected_md5)
					{
						Log($"Background {description} validation failed. Expected MD5: {expected_md5}, got MD5: {actual_md5}", true, 2);
					}
					else
					{
						return true;
					}
				}
				return false;
			}
			if(Validate())
			{
				return path;
			}
			DeleteFile(path, true);
			int attempts = 3;
			for(int i = 0; i < attempts; i++)
			{
				if(!File.Exists(path))
				{
					Log($"Downloading {description}...");
					Directory.CreateDirectory(App.LauncherDataPath);
					var web_client = new BpWebClient();
					web_client.DownloadFile(url, path);
					Log("success!", false);
				}
				if(Validate())
				{
					return path;
				}
				if(i == attempts - 1)
				{
					Log($"Giving up downloading {description}...", true, 2);
					return null;
				}
				DeleteFile(path, true);
				Log("Attempting to download again...");
			}
			return null;
		}

		private string CheckForExistingGameDirectory(string path)
		{
			if(string.IsNullOrEmpty(path))
			{
				return string.Empty;
			}

			var path_variants = new List<string>(new string[]
			{
				path.Replace(@"\BH3_Data", string.Empty),
				Path.Combine(path, "Games"),
				Path.Combine(path, "Honkai Impact 3rd"),
				Path.Combine(path, "Honkai Impact 3"),
				Path.Combine(path, "Honkai Impact 3rd game", "Games"),
				Path.Combine(path, "Honkai Impact 3 game", "Games"),
				Path.Combine(path, "Honkai Impact 3rd asia game", "Games"),
				Path.Combine(path, "Honkai Impact 3rd kr game", "Games"),
				Path.Combine(path, "Houkai3rd game", "Games")
			});

			foreach(var variant in path_variants)
			{
				if(string.IsNullOrEmpty(variant))
				{
					continue;
				}

				if(File.Exists(Path.Combine(variant, GameExeName)))
				{
					return variant;
				}
			}
			return string.Empty;
		}

		private int CheckForExistingGameClientServer(string path)
		{
			path = Path.Combine(path, @"BH3_Data\app.info");
			if(File.Exists(path))
			{
				var game_title_line = File.ReadLines(path).Skip(1).Take(1).First();
				if(!string.IsNullOrEmpty(game_title_line))
				{
					switch(game_title_line)
					{
						case "Honkai Impact 3rd":
							if(App.LauncherRegKey.GetValue("VersionInfoGlobal") == null)
							{
								return 0;
							}
							break;
						case "Honkai Impact 3":
							if(App.LauncherRegKey.GetValue("VersionInfoSEA") == null)
							{
								return 1;
							}
							break;
						case "崩坏3":
							if(App.LauncherRegKey.GetValue("VersionInfoCN") == null)
							{
								return 2;
							}
							break;
						case "崩壊3rd":
							// hack to determine whether it's JP or not
							if(path.Contains("Houkai3rd"))
							{
								if(App.LauncherRegKey.GetValue("VersionInfoJP") == null)
								{
									return 5;
								}
							}
							if(App.LauncherRegKey.GetValue("VersionInfoTW") == null)
							{
								return 3;
							}
							break;
						case "붕괴3rd":
							if(App.LauncherRegKey.GetValue("VersionInfoKR") == null)
							{
								return 4;
							}
							break;
					}
				}
			}
			return -1;
		}


		private void WriteVersionInfo(bool check_for_local_version = false, bool is_installed = false)
		{
			try
			{
				string game_config_ini_file = Path.Combine(GameInstallPath, "config.ini");
				IniData game_config_ini_data = null;
				var ini_parser = new FileIniDataParser();
				ini_parser.Parser.Configuration.AllowDuplicateKeys = true;
				ini_parser.Parser.Configuration.AllowDuplicateSections = true;
				ini_parser.Parser.Configuration.CaseInsensitive = true;
				ini_parser.Parser.Configuration.OverrideDuplicateKeys = true;
				if(File.Exists(game_config_ini_file))
				{
					game_config_ini_data = ini_parser.ReadFile(game_config_ini_file);
				}

				LocalVersionInfo version_info = LocalVersionInfo ??= new LocalVersionInfo();
				GameInfo game_info = LocalVersionInfo.GameInfo ??= new GameInfo();

				if(!PatchDownload)
				{
					string verStr = HYPGameSophonData["main"]["major"]["version"].ToString();
					game_info.Version = verStr;
				}
				else
				{
					game_info.Version = LocalVersionInfo.GameInfo.Version.ToString();
				}
				game_info.InstallPath = GameInstallPath;
				game_info.IsInstalled = is_installed;

				if(new DirectoryInfo(GameInstallPath).Parent == null)
				{
					throw new Exception("Installation directory cannot be drive root");
				}
				if(check_for_local_version)
				{
					var key = Registry.CurrentUser.OpenSubKey(GameRegistryPath);
					try
					{
						if(game_config_ini_data["General"]["game_version"] != null)
						{
							game_info.Version = game_config_ini_data["General"]["game_version"].AsSpan();
						}
						else
						{
							throw new NullReferenceException();
						}
					}
					catch
					{
						if(new DialogWindow(App.TextStrings["msgbox_install_title"], App.TextStrings["msgbox_install_existing_no_local_version_msg"], DialogWindow.DialogType.Question).ShowDialog() == false)
						{
							game_info.Version = default;
						}
					}
					if(key != null)
					{
						key.Close();
					}
				}
				Log("Writing game version info...");
				BpUtility.WriteToRegistry(RegistryVersionInfo, Encoding.UTF8.GetBytes(JsonSerializerNew.Serialize(version_info, JsonParseContext.Default.LocalVersionInfo)), RegistryValueKind.Binary);
				if(is_installed)
				{
					try
					{
						if(game_config_ini_data == null)
						{
							game_config_ini_data = new IniData();
						}
						game_config_ini_data.Configuration.AssigmentSpacer = string.Empty;
						game_config_ini_data["General"]["game_version"] = game_info.Version.ToString("N");
						ini_parser.WriteFile(game_config_ini_file, game_config_ini_data, new UTF8Encoding(false));
					}
					catch(Exception ex)
					{
						Log($"Failed to write version info to game config.ini: {ex.Message}", true, 2);
					}
					try
					{
						string hyp_registry_path = null;
						switch(Server)
						{
							case HI3Server.GLB:
								// If this file exists, then it must be the Epic version
								if(File.Exists(Path.Combine(GameInstallPath, "sdk_pkg_version")))
								{
									hyp_registry_path = @"SOFTWARE\Cognosphere\HYP\standalone\1_3\bh3_global\ACQazS79kX";
									break;
								}
								goto default;
							case HI3Server.CN:
								hyp_registry_path = @"SOFTWARE\miHoYo\HYP\1_1";
								break;
							default:
								hyp_registry_path = @"SOFTWARE\Cognosphere\HYP\1_0";
								break;
						}
						var key = Registry.CurrentUser.OpenSubKey($@"{hyp_registry_path}\{GameInstallRegistryName}", true);
						if(key != null)
						{
							key.SetValue("GameInstallPath", GameInstallPath);
							key.Close();
						}
					}
					catch(Exception ex)
					{
						Log($"Failed to write installation path to HoYoPlay registry: {ex.Message}", true, 2);
					}
				}
				Log("success!", false);
			}
			catch(Exception ex)
			{
				Status = LauncherStatus.Error;
				Log($"Failed to write version info:\n{ex}", true, 1);
				new DialogWindow(App.TextStrings["msgbox_generic_error_title"], App.TextStrings["msgbox_generic_error_msg"]).ShowDialog();
			}
		}

		private void ResetVersionInfo(bool DeleteGame = false)
		{
			if(DeleteGame)
			{
				try
				{
					if(Directory.Exists(GameInstallPath))
					{
						new DirectoryInfo(GameInstallPath).Attributes &= ~FileAttributes.ReadOnly;
						Directory.Delete(GameInstallPath, true);
					}
				}
				catch(Exception ex)
				{
					Log($"Failed to delete game directory: {ex.Message}", true, 2);
				}
			}
			try{App.LauncherRegKey.DeleteValue(RegistryVersionInfo);}catch{}
			Dispatcher.Invoke(() => {LaunchButton.Content = App.TextStrings["button_download"];});
		}
	}
}
