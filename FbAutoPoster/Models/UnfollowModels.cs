using System.Collections.Generic;

namespace FbAutoPoster.Models
{
    public class UnfollowConfig
    {
        public string SelectedIdentityId { get; set; } = string.Empty;
        public int MinDelaySeconds { get; set; } = 2;
        public int MaxDelaySeconds { get; set; } = 5;
        /// <summary>0 = không giới hạn (unfollow toàn bộ danh sách đang theo dõi).</summary>
        public int MaxUnfollowCount { get; set; } = 0;
        public string ExcludeNamesText { get; set; } = string.Empty;
        public string PreferredBrowserChannel { get; set; } = "chrome";
    }

    public class UnfollowRunOptions
    {
        public string BrowserChannel { get; set; } = "chrome";
        public int MinDelaySeconds { get; set; } = 2;
        public int MaxDelaySeconds { get; set; } = 5;
        public int MaxUnfollowCount { get; set; } = 0;
        public bool DryRun { get; set; }
        public List<string> ExcludeNames { get; set; } = new();
    }

    public class UnfollowProgress
    {
        public int UnfollowedCount { get; set; }
        public int SkippedCount { get; set; }
        public int FailedCount { get; set; }
        public string LastProcessedName { get; set; } = string.Empty;
        public string StatusMessage { get; set; } = string.Empty;
    }
}
