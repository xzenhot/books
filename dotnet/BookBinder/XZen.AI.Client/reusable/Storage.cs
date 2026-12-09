using XZen.AI.Workflows.genai.models;
using XZen.AI.Workflows.Utility;

using Microsoft.Data.Sqlite;

using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MongoDB.Driver.Linq;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using System.Collections.Concurrent;


namespace XZen.AI.Workflows.reusable
{

    public interface IStorage
    {
        string Name { get; set; }
        string Type { get; set; }
        string RootPath { get; set; }

        string GetDocumentRoot(string relativePath);

        string ReadText(string relativeFileKey);
        string WriteText(string relativeFileKey, string text);

        bool ContainsKey(string relativeFileKey);
        int ClearKeys(string fullPath);
        int ClearKeys();

    }

    public class Storage : IStorage
    {
        public Storage() { }
        public string Name { get; set; }
        public string Type { get; set; }
        public string RootPath { get; set; }

        public Storage(string name, string type, string absoluteRootPath = "/")
        {
            this.Name = name;
            this.Type = type;
            this.RootPath = absoluteRootPath;
        }
        private string NormalizePath(string path)
        {
            return path.Replace("\\\\", "/").Replace("\\", "/").Trim('/');
        }
        public virtual string GetDocumentRoot(string relativePath)
        {
            relativePath = NormalizePath(relativePath);
            var path = Path.Combine(RootPath, relativePath);
            path = NormalizePath(path);
            //path = Path.Combine(RootPath, path);
            return path;
        }

        public virtual string ReadText(string relativeFileKey)
        {
            var fullPath = GetDocumentRoot(relativeFileKey);
            var text = DiskManagerExtension.ReadContentWithFullPath(fullPath);
            return text;
        }
        public virtual JObject ReadJson(string relativeFileKey)
        {
            var fullPath = GetDocumentRoot(relativeFileKey);
            var text = DiskManagerExtension.ReadContentWithFullPath(fullPath);
            return JsonConvert.DeserializeObject<JObject>(text);
        }
        public virtual string WriteText(string relativeFileKey, string text)
        {
            var fullPath = GetDocumentRoot(relativeFileKey);
            DiskManagerExtension.WriteContentToFullPath(fullPath, text);
            return text;
        }

        public virtual bool ContainsKey(string relativeFileKey)
        {
            var fullPath = GetDocumentRoot(relativeFileKey);
            bool exists = File.Exists(fullPath);
            return exists;
        }
        public virtual int ClearKeys(string fullPath)
        {
            int op = 0;
            DirectoryInfo dr = new DirectoryInfo(fullPath);
            if (!dr.Exists) return op;
            var dirs = dr.GetDirectories();
            op = dirs.Length;
            foreach (var item in dirs)
            {
                try
                {
                    Directory.Delete(item.FullName, true);
                }
                catch (Exception ex)
                {
                    Logger.LogWarning($"Could not delete directory '{item.FullName}' during ClearKeys: {ex.Message}", "Storage.ClearKeys");
                }
            }
            return op;
        }
        public virtual int ClearKeys()
        {
            return ClearKeys(RootPath);
        }


    }
    public class DiskStorage : Storage, IStorage
    {
        public List<ObjectKeyValue> MasterDatabase { get; set; } = new List<ObjectKeyValue>();
        string _rootPath { get; set; }
        string _dbFile = string.Empty;
        public DiskStorage(string name, string root) : base(name, "Disk", root)
        {
            _rootPath = root;
            if (Directory.Exists(root))
            {
                _dbFile = Path.Combine(root, "_storage_keys.txt");
            }
            else
            {
                Directory.CreateDirectory(root);
                _dbFile = Path.Combine(root, "_storage_keys.txt");
                File.Create(_dbFile).Close();
            }
            //ReloadMaster();
        }

        //public int ReloadMaster()
        //{
        //    MasterDatabase.Clear();
        //    if (File.Exists(_dbFile))
        //    {
        //        var lines = File.ReadAllLines(_dbFile);
        //        foreach (var line in lines)
        //        {
        //            var parts = line.Split('=');
        //            if (parts.Length == 2)
        //            {
        //                MasterDatabase.Add(new ObjectKeyValue { Key = parts[0], Value = parts[1] });
        //            }
        //        }
        //    }
        //    else
        //    {
        //        File.Create(_dbFile).Close();
        //    }
        //    return 0;// MasterDatabase.Count;
        //}


    }


    public class MongoDbStorage : Storage, IStorage
    {
        private readonly IMongoDatabase _database;
        private readonly IMongoCollection<MongoDocument> _documents;
        private readonly IMongoCollection<ObjectKeyValue> _meta;
        private readonly string _connection;

        public MongoDbStorage(string connection, string rootPath = "mongodb://localhost:27017/", string dbName = "BookWriter")
            : base(connection, "MongoDb", rootPath)
        {
            _connection = connection;
            var client = new MongoClient(_connection);
            _database = client.GetDatabase(dbName);

            EnsureCollectionExists("documents");
            EnsureCollectionExists("meta");

            _documents = _database.GetCollection<MongoDocument>("documents");
            _meta = _database.GetCollection<ObjectKeyValue>("meta");


            // Collections are created lazily, but we can still reference them
            _documents = _database.GetCollection<MongoDocument>("documents");
            _meta = _database.GetCollection<ObjectKeyValue>("meta");
        }
        private void EnsureCollectionExists(string name)
        {
            var collections = _database.ListCollectionNames().ToList();
            if (!collections.Contains(name))
            {
                _database.CreateCollection(name);
            }
        }


        public override string GetDocumentRoot(string relativePath)
        {
            // MongoDB does not use file paths, just return the key
            return relativePath;
        }

        public override string ReadText(string relativeFileKey)
        {
            EnsureCollectionExists("documents");

            // Check if collection exists
            var collections = _database.ListCollectionNames().ToList();
            if (!collections.Contains("documents"))
                return string.Empty;

            var filter = Builders<MongoDocument>.Filter.Eq(x => x.Key, relativeFileKey);
            var doc = _documents.Find(filter).FirstOrDefault();
            return doc?.Content ?? string.Empty;
        }

        public override string WriteText(string relativeFileKey, string text)
        {
            EnsureCollectionExists("documents");

            var filter = Builders<MongoDocument>.Filter.Eq(x => x.Key, relativeFileKey);
            var update = Builders<MongoDocument>.Update.Set(x => x.Content, text);
            var options = new UpdateOptions { IsUpsert = true };
            _documents.UpdateOne(filter, update, options);
            return text;
        }

        public override bool ContainsKey(string relativeFileKey)
        {
            EnsureCollectionExists("documents");

            var collections = _database.ListCollectionNames().ToList();
            if (!collections.Contains("documents"))
                return false;

            var filter = Builders<MongoDocument>.Filter.Eq(x => x.Key, relativeFileKey);
            return _documents.Find(filter).Any();
        }

        public override int ClearKeys(string fullPath)
        {
            EnsureCollectionExists("documents");

            var collections = _database.ListCollectionNames().ToList();
            if (!collections.Contains("documents"))
                return 0;

            var filter = Builders<MongoDocument>.Filter.Empty;
            var result = _documents.DeleteMany(filter);
            return (int)result.DeletedCount;
        }

        public override int ClearKeys()
        {
            return ClearKeys("");
        }

        // Helper class for document storage
        public class MongoDocument
        {
            [BsonId]
            [BsonRepresentation(BsonType.ObjectId)]
            public string Id { get; set; }


            public string Key { get; set; }
            public string Content { get; set; }
        }
    }

    public class MemoryStorage : Storage, IStorage
    {
        private readonly ConcurrentDictionary<string, string> _store = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public MemoryStorage(string name) : base(name, "Memory", "memory://")
        {
        }

        public override string GetDocumentRoot(string relativePath)
        {
            // Memory storage uses keys directly instead of file paths
            return relativePath;
        }

        public override string ReadText(string relativeFileKey)
        {
            return _store.TryGetValue(relativeFileKey, out string content) ? content : string.Empty;
        }

        public override string WriteText(string relativeFileKey, string text)
        {
            _store.AddOrUpdate(relativeFileKey, text, (key, oldValue) => text);
            return text;
        }

        public override bool ContainsKey(string relativeFileKey)
        {
            return _store.ContainsKey(relativeFileKey);
        }

        public override int ClearKeys(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath))
            {
                int count = _store.Count;
                _store.Clear();
                return count;
            }

            int removedCount = 0;
            var keysToRemove = _store.Keys.Where(k => k.StartsWith(fullPath, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var key in keysToRemove)
            {
                if (_store.TryRemove(key, out _))
                {
                    removedCount++;
                }
            }
            return removedCount;
        }

        public override int ClearKeys()
        {
            return ClearKeys(string.Empty);
        }
    }

    public class SqliteStorage : Storage, IStorage
    {
        private readonly string _connectionString;

        public SqliteStorage(string name, string dbFilePath = "BookWriter.db") : base(name, "Sqlite", dbFilePath)
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = dbFilePath
            };
            _connectionString = builder.ToString();
            EnsureTableExists();
        }

        private void EnsureTableExists()
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            var command = connection.CreateCommand();
            command.CommandText = @"
                CREATE TABLE IF NOT EXISTS Documents (
                    Key TEXT PRIMARY KEY,
                    Content TEXT
                );
            ";
            command.ExecuteNonQuery();
        }

        public override string GetDocumentRoot(string relativePath)
        {
            return relativePath; // SQLite uses the key directly
        }

        public override string ReadText(string relativeFileKey)
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            var command = connection.CreateCommand();
            command.CommandText = "SELECT Content FROM Documents WHERE Key = $key";
            command.Parameters.AddWithValue("$key", relativeFileKey);

            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                return reader.GetString(0);
            }
            return string.Empty;
        }

        public override string WriteText(string relativeFileKey, string text)
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            var command = connection.CreateCommand();
            // Upsert syntax: Update the existing content if the Key already exists
            command.CommandText = @"
                INSERT INTO Documents (Key, Content)
                VALUES ($key, $content)
                ON CONFLICT(Key) DO UPDATE SET Content = excluded.Content;
            ";
            command.Parameters.AddWithValue("$key", relativeFileKey);
            command.Parameters.AddWithValue("$content", text ?? string.Empty);
            command.ExecuteNonQuery();

            return text;
        }

        public override bool ContainsKey(string relativeFileKey)
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            var command = connection.CreateCommand();
            command.CommandText = "SELECT 1 FROM Documents WHERE Key = $key";
            command.Parameters.AddWithValue("$key", relativeFileKey);

            using var reader = command.ExecuteReader();
            return reader.HasRows;
        }

        public override int ClearKeys(string fullPath)
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            var command = connection.CreateCommand();

            if (string.IsNullOrEmpty(fullPath))
            {
                command.CommandText = "DELETE FROM Documents";
            }
            else
            {
                command.CommandText = "DELETE FROM Documents WHERE Key LIKE $key";
                command.Parameters.AddWithValue("$key", fullPath + "%");
            }

            return command.ExecuteNonQuery();
        }

        public override int ClearKeys()
        {
            return ClearKeys(string.Empty);
        }
    }

  
}
