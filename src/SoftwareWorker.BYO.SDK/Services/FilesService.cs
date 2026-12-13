using SoftwareWorker.BYO.SDK.Constants;

namespace SoftwareWorker.BYO.SDK.Services
{
    /// <summary>
    /// Text files saved under a key, the way settings and secrets are, so token replacement inserts a file's contents
    /// with <c>{{Key}}</c>. Saving copies the contents into <see cref="FilesFilePath"/>: later changes to the original
    /// file are picked up only when it is saved again. A key is unique across settings, secrets and files.
    /// </summary>
    public static class FilesService
    {
        public static string FilesFilePath { get; set; } = SystemConstants.STORAGE_FILES_FILE;

        /// <summary>Returns the saved contents of the file with exactly this key, or null with an error when there is none.</summary>
        public static string? Get(string key)
        {
            if (StorageService.LoadDictionary(FilesFilePath).TryGetValue(key, out var contents))
            {
                return contents;
            }

            UserInterfaceService.ShowError($"Error: Key '{key}' was not found in Files.");
            return null;
        }

        /// <summary>Returns the saved files whose keys start with <paramref name="startsWithKey"/>, or null when there are none.</summary>
        public static Dictionary<string, string>? GetList(string startsWithKey = "")
        {
            var result = StorageService.LoadDictionary(FilesFilePath)
                .Where(file => file.Key.StartsWith(startsWithKey, StringComparison.Ordinal))
                .ToDictionary(file => file.Key, file => file.Value);

            return result.Count > 0 ? result : null;
        }

        public static bool ContainsKey(string key)
        {
            return StorageService.LoadDictionary(FilesFilePath).ContainsKey(key);
        }

        /// <summary>
        /// Saves <paramref name="contents"/> under <paramref name="key"/>, replacing a file saved with that key.
        /// Returns the contents, or null with an error when a setting or secret already uses the key.
        /// </summary>
        public static string? Update(string key, string contents)
        {
            if (SettingsService.GetList()?.ContainsKey(key) == true)
            {
                UserInterfaceService.ShowError($"Error: Cannot add key '{key}' to Files because it already exists in Settings. Delete the existing entry first.");
                return null;
            }

            if (StorageService.LoadDictionary(SecretsService.SecretsFilePath).ContainsKey(key))
            {
                UserInterfaceService.ShowError($"Error: Cannot add key '{key}' to Files because it already exists in Secrets. Delete the existing entry first.");
                return null;
            }

            var files = StorageService.LoadDictionary(FilesFilePath);
            files[key] = contents;
            StorageService.SaveDictionary(FilesFilePath, files);

            return contents;
        }

        /// <summary>Deletes the file saved with exactly this key. Returns false, with an error, when there is none.</summary>
        public static bool Delete(string key)
        {
            var files = StorageService.LoadDictionary(FilesFilePath);

            if (!files.Remove(key))
            {
                UserInterfaceService.ShowError($"Error: Key '{key}' was not found in Files.");
                return false;
            }

            StorageService.SaveDictionary(FilesFilePath, files);
            return true;
        }

        /// <summary>
        /// Reads a text file the way <c>byo files set</c> and <c>{{File:path}}</c> tokens do. Spaces and double quotes
        /// around the path are removed, a relative path is resolved against <paramref name="baseDirectory"/>, and a
        /// leading <c>~</c> against the user's home folder. The file is read as UTF-8 unless it starts with a byte order mark.
        /// </summary>
        /// <param name="path">The path as the user wrote it.</param>
        /// <param name="fullPath">The absolute path that was read, when the path could be resolved.</param>
        /// <param name="contents">The file's text, exactly as stored.</param>
        /// <param name="error">Why the file could not be read.</param>
        /// <param name="baseDirectory">The folder a relative path is resolved against; the current directory when null.</param>
        /// <returns>True when the file was read; otherwise false, with <paramref name="error"/> set.</returns>
        public static bool TryReadTextFile(string path, out string fullPath, out string contents, out string error, string? baseDirectory = null)
        {
            fullPath = string.Empty;
            contents = string.Empty;
            error = string.Empty;

            path = path.Trim();
            if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
            {
                path = path[1..^1].Trim();
            }

            if (path.Length == 0)
            {
                error = "the file path is empty";
                return false;
            }

            try
            {
                var expandedPath = ExpandHomeDirectory(path);
                fullPath = baseDirectory is null
                    ? Path.GetFullPath(expandedPath)
                    : Path.GetFullPath(expandedPath, Path.GetFullPath(baseDirectory));
                if (Directory.Exists(fullPath))
                {
                    error = $"'{fullPath}' is a folder, not a file";
                    return false;
                }

                var text = File.ReadAllText(fullPath);
                if (text.Contains('\0'))
                {
                    error = $"'{fullPath}' is not a text file";
                    return false;
                }

                contents = text;
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                error = exception.Message;
                return false;
            }
        }

        private static string ExpandHomeDirectory(string path)
        {
            if (path != "~" && !path.StartsWith("~/", StringComparison.Ordinal) && !path.StartsWith(@"~\", StringComparison.Ordinal))
            {
                return path;
            }

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return path.Length <= 2 ? home : Path.Combine(home, path[2..]);
        }
    }
}
