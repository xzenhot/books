using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using System.Diagnostics;

namespace XZen.AI.Workflows.reusable
{
    public static class DiskManagerExtension
    {
      

        public static string WriteToFileText(this string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
            return path;
        }
        public static string WriteToFileJson(this string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
            return path;
        }
        public static string WriteToFileTextDummy(this string path)
        {
            path.WriteToFileText(string.Empty);
            return path;
        }
        public static string WriteToFileJsonDummy(this string path)
        {
            path.WriteToFileJson("{}");
            return path;
        }
        public static string ReadContentWithFullPath(string full_key_path)
        {
            if (File.Exists(full_key_path))
            {
                return File.ReadAllText(full_key_path);
            }
            return string.Empty;
        }
        public static T ReadAsJsonFromFullPath<T>(string filePath)
        {
            if (File.Exists(filePath))
            {
                var json = File.ReadAllText(filePath);
                return JsonConvert.DeserializeObject<T>(json);
            }
            return default(T);
        }
        public static void WriteContentToFullPath(string filePath, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath));
            File.WriteAllText(filePath, content);
        }
        public static void AppendContentToFullPath(string filePath, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath));
            File.AppendAllText(filePath, content);
        }
        public static void WriteJsonToFullPath<T>(string filePath, T obj)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath));
            var json = JsonConvert.SerializeObject(obj, Formatting.Indented);
            File.WriteAllText(filePath, json);
        }

        public static string ReadFromFileAsText(string promptTemplatePathSource)
        {
            return ReadContentWithFullPath(promptTemplatePathSource);
        }

      
    }
}
