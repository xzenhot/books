using XZen.AI.Workflows.reusable;
using Newtonsoft.Json;

namespace XZen.AI.Workflows.genai.models
{

    public class ChatMessage
    {
        public string Name { get; set; }
        public string SdkType { get; set; }
        public string Model { get; set; }
        public string Role { get; set; }
        public string Content { get; set; }
        public DateTime Created { get; set; } = DateTime.Now;

        /// <summary>
        /// Reasoning text emitted by thinking models (e.g. <c>deepseek-r1</c>). Kept apart from
        /// <see cref="Content"/> so it is never sent back as an answer.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string Thinking { get; set; }

        /// <summary>Tools the assistant turn wants executed. Null for ordinary turns.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<ToolCall> ToolCalls { get; set; }

        /// <summary>Set on <c>role:"tool"</c> messages: the call this message answers.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string ToolCallId { get; set; }
    }
    public enum MessageRole
    {
        System,
        User,
        Assistant,
        Tool
    }
    public class ObjectKeyValue
    {
        public string Key { get; set; }
        public string Value { get; set; }

        public object ToObject()
        {
            return new { Key, Value };
        }
    }
    public interface IHistoryMessage
    {
        List<ChatMessage> Messages { get; set; }
    }
    public class HistoryMessage
    {
        public List<ChatMessage> Messages { get; set; }
    }
    public interface IHistory : IHistoryMessage
    {
        void Read();
        void Save();

        void Add(ChatMessage message);
        void Add(string role, string content, GenAICredential credential);
        void Clear();
        void ReadSystemUser();
    }

    public class DiskHistory : HistoryMessage, IHistory
    {
        public static int MAX_HISTORY = 10;
        string _dbFile = "chat.json";
        public IStorage _storage { get; }

        public DiskHistory(IStorage storage)
        {
            _storage = storage;
            Messages = new List<ChatMessage>();
        }
        public void Add(ChatMessage message)
        {
            Messages.Add(message);
            Save();
        }    
        public void Add(string role, string content, GenAICredential credential)
        {
            Messages.Add(new ChatMessage { Role = role, Content = content, Name = credential.Name, SdkType = credential.SdkType, Model = credential.Model });
            Save();
        }
        public void Read()
        {
            var copy = JsonConvert.DeserializeObject<HistoryMessage>(_storage.ReadText(_dbFile));
            if (copy != null)
            {
                Messages = copy?.Messages;
                if (Messages == null)
                {
                    Messages = new List<ChatMessage>();
                }
                if (Messages.Any() && Messages.Count > MAX_HISTORY)
                {
                    Messages = Messages.OrderBy(x => x.Created).TakeLast(MAX_HISTORY * 3 ).ToList();
                }
            }
            else
            {
                _storage.WriteText(_dbFile, JsonConvert.SerializeObject(this, Formatting.Indented));
            }
        }
        public void ReadSystemUser()
        {
            var copy = JsonConvert.DeserializeObject<HistoryMessage>(_storage.ReadText(_dbFile));
            if (copy != null)
            {
                Messages = new List<ChatMessage>();
                var systemMessages = copy?.Messages.Where(x => x.Role == "system").OrderBy(x=>x.Created).TakeLast(1);
                var userMessages = copy?.Messages.Where(x => x.Role == "user").OrderBy(x => x.Created).TakeLast(MAX_HISTORY * 3);
                var assistantMessages = copy?.Messages.Where(x => x.Role == "assistant").OrderBy(x => x.Created).TakeLast(MAX_HISTORY);
                if (systemMessages != null) Messages.AddRange(systemMessages);
                if (userMessages != null) Messages.AddRange(userMessages);
                if (assistantMessages != null) Messages.AddRange(assistantMessages);
                Messages = Messages.OrderBy(x => x.Created).ToList();
            }
        }
        public void Save()
        {
            _storage.WriteText(_dbFile, JsonConvert.SerializeObject(this, Formatting.Indented));
        }

        public void Clear()
        {
            Messages.Clear();
        }

    }

}
