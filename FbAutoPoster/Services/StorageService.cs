using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using FbAutoPoster.Models;

namespace FbAutoPoster.Services
{
    public class StorageService
    {
        private readonly string _dataDir;
        private readonly string _templatesPath;
        private readonly string _workspacePath;
        private readonly string _strollConfigPath;
        private readonly string _unfollowConfigPath;
        private readonly string _leaveGroupConfigPath;
        private readonly string _visitFriendsConfigPath;
        private readonly string _ttsConfigPath;
        private readonly string _shopeeLiveConfigPath;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        public StorageService()
        {
            _dataDir = AppPaths.DataDirectory;
            Directory.CreateDirectory(_dataDir);

            _templatesPath = Path.Combine(_dataDir, "templates.json");
            _workspacePath = Path.Combine(_dataDir, "workspace.json");
            _strollConfigPath = Path.Combine(_dataDir, "stroll_config.json");
            _unfollowConfigPath = Path.Combine(_dataDir, "unfollow_config.json");
            _leaveGroupConfigPath = Path.Combine(_dataDir, "leave_group_config.json");
            _visitFriendsConfigPath = Path.Combine(_dataDir, "visit_friends_config.json");
            _ttsConfigPath = Path.Combine(_dataDir, "tts_config.json");
            _shopeeLiveConfigPath = Path.Combine(_dataDir, "shopee_live_config.json");
        }

        public List<PostTemplate> LoadTemplates()
        {
            if (!File.Exists(_templatesPath))
                return CreateSampleTemplates();

            try
            {
                string json = File.ReadAllText(_templatesPath);
                return JsonSerializer.Deserialize<List<PostTemplate>>(json, JsonOptions) ?? new List<PostTemplate>();
            }
            catch
            {
                return new List<PostTemplate>();
            }
        }

        public void SaveTemplates(IEnumerable<PostTemplate> templates)
        {
            string json = JsonSerializer.Serialize(templates, JsonOptions);
            File.WriteAllText(_templatesPath, json);
        }

        public AccountWorkspaceData LoadWorkspace()
        {
            if (!File.Exists(_workspacePath))
                return CreateSampleWorkspace();

            try
            {
                string json = File.ReadAllText(_workspacePath);
                var data = JsonSerializer.Deserialize<AccountWorkspaceData>(json, JsonOptions) ?? CreateSampleWorkspace();
                data.Identities ??= new List<PostingIdentity>();
                data.Groups ??= new List<FacebookGroupItem>();
                data.GroupsByIdentity ??= new Dictionary<string, List<FacebookGroupItem>>();

                // Tự động ánh xạ dữ liệu legacy Groups -> GroupsByIdentity["acc_personal"] nếu chưa có
                if (data.GroupsByIdentity.Count == 0 && data.Groups.Count > 0)
                {
                    var personal = data.Identities.Find(x => x.Type == IdentityType.PersonalAccount);
                    if (personal != null)
                    {
                        data.SetGroupsForIdentity(personal.Id, data.Groups);
                    }
                }

                return data;
            }
            catch
            {
                return CreateSampleWorkspace();
            }
        }

        public void SaveWorkspace(AccountWorkspaceData data)
        {
            string json = JsonSerializer.Serialize(data, JsonOptions);
            File.WriteAllText(_workspacePath, json);
        }

        public StrollConfig LoadStrollConfig()
        {
            if (!File.Exists(_strollConfigPath))
                return new StrollConfig();

            try
            {
                string json = File.ReadAllText(_strollConfigPath);
                return JsonSerializer.Deserialize<StrollConfig>(json, JsonOptions) ?? new StrollConfig();
            }
            catch
            {
                return new StrollConfig();
            }
        }

        public void SaveStrollConfig(StrollConfig config)
        {
            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(_strollConfigPath, json);
        }

        public UnfollowConfig LoadUnfollowConfig()
        {
            if (!File.Exists(_unfollowConfigPath))
                return new UnfollowConfig();

            try
            {
                string json = File.ReadAllText(_unfollowConfigPath);
                return JsonSerializer.Deserialize<UnfollowConfig>(json, JsonOptions) ?? new UnfollowConfig();
            }
            catch
            {
                return new UnfollowConfig();
            }
        }

        public void SaveUnfollowConfig(UnfollowConfig config)
        {
            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(_unfollowConfigPath, json);
        }

        public LeaveGroupConfig LoadLeaveGroupConfig()
        {
            if (!File.Exists(_leaveGroupConfigPath))
                return new LeaveGroupConfig();

            try
            {
                string json = File.ReadAllText(_leaveGroupConfigPath);
                return JsonSerializer.Deserialize<LeaveGroupConfig>(json, JsonOptions) ?? new LeaveGroupConfig();
            }
            catch
            {
                return new LeaveGroupConfig();
            }
        }

        public void SaveLeaveGroupConfig(LeaveGroupConfig config)
        {
            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(_leaveGroupConfigPath, json);
        }

        public VisitFriendsConfig LoadVisitFriendsConfig()
        {
            if (!File.Exists(_visitFriendsConfigPath))
                return new VisitFriendsConfig();

            try
            {
                string json = File.ReadAllText(_visitFriendsConfigPath);
                return JsonSerializer.Deserialize<VisitFriendsConfig>(json, JsonOptions) ?? new VisitFriendsConfig();
            }
            catch
            {
                return new VisitFriendsConfig();
            }
        }

        public void SaveVisitFriendsConfig(VisitFriendsConfig config)
        {
            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(_visitFriendsConfigPath, json);
        }

        public TextToSpeechConfig LoadTtsConfig()
        {
            if (!File.Exists(_ttsConfigPath))
                return new TextToSpeechConfig();

            try
            {
                string json = File.ReadAllText(_ttsConfigPath);
                return JsonSerializer.Deserialize<TextToSpeechConfig>(json, JsonOptions) ?? new TextToSpeechConfig();
            }
            catch
            {
                return new TextToSpeechConfig();
            }
        }

        public void SaveTtsConfig(TextToSpeechConfig config)
        {
            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(_ttsConfigPath, json);
        }

        public ShopeeLiveConfig LoadShopeeLiveConfig()
        {
            if (!File.Exists(_shopeeLiveConfigPath))
                return new ShopeeLiveConfig();

            try
            {
                string json = File.ReadAllText(_shopeeLiveConfigPath);
                return JsonSerializer.Deserialize<ShopeeLiveConfig>(json, JsonOptions) ?? new ShopeeLiveConfig();
            }
            catch
            {
                return new ShopeeLiveConfig();
            }
        }

        public void SaveShopeeLiveConfig(ShopeeLiveConfig config)
        {
            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(_shopeeLiveConfigPath, json);
        }

        private static AccountWorkspaceData CreateSampleWorkspace()
        {
            var data = new AccountWorkspaceData
            {
                Identities = new List<PostingIdentity>
                {
                    new() { Id = "acc_personal", Name = "Tài khoản cá nhân (Mặc định)", Type = IdentityType.PersonalAccount },
                    new() { Id = "page_sample_1", Name = "Fanpage Shop Mẫu A", Type = IdentityType.FanPage },
                    new() { Id = "page_sample_2", Name = "Fanpage Shop Mẫu B", Type = IdentityType.FanPage }
                }
            };

            for (int i = 1; i <= 8; i++)
            {
                data.Groups.Add(new FacebookGroupItem
                {
                    GroupId = $"G{i}",
                    GroupName = $"G{i} - Nhóm mẫu #{i} (hãy bấm Đồng bộ FB để nạp nhóm thật)",
                    GroupUrl = $"https://www.facebook.com/groups/sample_group_{i}/"
                });
            }

            return data;
        }

        private static List<PostTemplate> CreateSampleTemplates()
        {
            return new List<PostTemplate>
            {
                new()
                {
                    TemplateName = "Bài đăng BA",
                    SelectedIdentityId = "acc_personal",
                    Content = "Nội dung mẫu cho bài đăng BA.\nBạn có thể chỉnh sửa và bấm Lưu mẫu.",
                    SelectedGroupIds = new List<string> { "G1", "G2", "G8" }
                },
                new()
                {
                    TemplateName = "Bài đăng BB",
                    SelectedIdentityId = "page_sample_1",
                    Content = "Nội dung mẫu cho bài đăng BB (đăng bằng Fanpage).",
                    SelectedGroupIds = new List<string> { "G1", "G4", "G5" }
                },
                new()
                {
                    TemplateName = "Bài đăng BC",
                    SelectedIdentityId = "page_sample_2",
                    Content = "Nội dung mẫu cho bài đăng BC.",
                    SelectedGroupIds = new List<string> { "G3", "G6", "G7" }
                }
            };
        }
    }
}
