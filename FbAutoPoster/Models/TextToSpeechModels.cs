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
        public string Engine { get; set; } = "gemini";
        public string SelectedVoiceId { get; set; } = "Leda";
        public double Speed { get; set; } = 1.0;
        public int PitchHz { get; set; } = 0;
        public int Volume { get; set; } = 100;
        public string FptApiKey { get; set; } = string.Empty;
        public string GeminiApiKey { get; set; } = string.Empty;
        public string GeminiModel { get; set; } = "gemini-3.8-flash-tts";
        public string GeminiStylePrompt { get; set; } = "giọng trẻ trung, chỉnh chu, tự nhiên, phát âm tiếng Việt rõ ràng";
        public bool SplitToMultipleFiles { get; set; }
        public bool SplitAlsoByComma { get; set; }
        public string OutputDirectory { get; set; } = string.Empty;
        public string LastText { get; set; } = "Xin chào! Đây là giọng đọc AI Tiếng Việt trẻ trung và chỉnh chu từ Gemini AI TTS.";
    }
}
