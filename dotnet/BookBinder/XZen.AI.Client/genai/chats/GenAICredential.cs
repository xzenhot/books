namespace XZen.AI.Workflows.genai.models
{
    public class GenAICredential
    {
        public string Name { get; set; } = "";
        public string? SdkType { get; set; }
        public string? Model { get; set; }
        public string? ApiKey { get; set; }
        public string? Url { get; set; }
        public string? Email { get; set; }
        public int? TimeoutSeconds { get; set; }
        public Dictionary<string, string>? Config { get; set; }

        public override string ToString()
        {
            return $"{Name}.{SdkType}.{Model}.{Email}";
        }
    }
}
