namespace FbAutoPoster.Models
{
    public class TtsVoiceOption
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Engine { get; set; } = "online";
    }

    public class TextToSpeechConfig
    {
        public string Engine { get; set; } = "online";
        public string SelectedVoiceId { get; set; } = "vi";
        public double Speed { get; set; } = 1.0;
        public int Volume { get; set; } = 100;
        public string OutputDirectory { get; set; } = string.Empty;
        public string LastText { get; set; } = "Xin chào! Đây là tính năng chuyển văn bản thành giọng nói tích hợp sẵn trong Auto Poster.";
    }
}
