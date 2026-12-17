using SoftwareWorker.BYO.SDK.Constants;

namespace SoftwareWorker.BYO.SDK.Services
{
    /// <summary>
    /// Text files saved under a key, the way settings and secrets are, so token replacement inserts a file's contents
    /// with <c>{{Key}}</c>. Saving keeps only the file's full path in <see cref="FilesFilePath"/>, never its contents:
    /// the file is read each time the key is used, so edits to it are picked up without saving it again.
    /// A key is unique across settings, secrets and files.
    /// </summary>
    public static class FilesService
    {
        public static string FilesFilePath { get; set; } = SystemConstants.STORAGE_FILES_FILE;

        /// <summary>Returns the path saved with exactly this key, or null with an error when there is none.</summary>
        public static string? GetPath(string key)
        {
            if (StorageService.LoadDictionary(FilesFilePath).TryGetValue(key, out var path))
            {
                return path;
            }

            UserInterfaceService.ShowError($"Error: Key '{key}' was not found in Files.");
            return null;
        }

        /// <summary>
        /// Reads the file saved under exactly this key, as it is on disk now.
        /// </summary>
        /// <param name="key">The key the file was saved under.</param>
        /// <param name="fullPath">The path that was read, when the key holds one.</param>
        /// <param name="contents">The file's text, exactly as stored.</param>
        /// <param name="error">Why the file could not be read. It never contains a saved value that is not a path.</param>
        /// <returns>True when the file was read; otherwise false, with <paramref name="error"/> set.</returns>
        public static bool TryReadSavedFile(string key, out string fullPath, out string contents, out string error)
        {
            fullPath = string.Empty;
            contents = string.Empty;

            if (!StorageService.LoadDictionary(FilesFilePath).TryGetValue(key, out var savedPath))
            {
                error = $"no file is saved under key '{key}'";
                return false;
            }

            if (!IsSavedPath(savedPath))
            {
                error = $"key '{key}' holds a copy of a file's contents, saved by an earlier version of BYO, instead of its path. " +
                    $"Delete it with 'byo configuration files delete --key {key}' and save the path with 'byo configuration files set --key {key} --file <path>'";
                return false;
            }

            return TryReadTextFile(savedPath, out fullPath, out contents, out error);
        }

        /// <summary>
        /// Whether a value in <see cref="FilesFilePath"/> is a path. Earlier versions of BYO saved a copy of the
        /// file's contents instead, and those values must never be shown or read as paths.
        /// </summary>
        public static bool IsSavedPath(string savedValue)
        {
            return !savedValue.Contains('\n') && Path.IsPathFullyQualified(savedValue);
        }

        /// <summary>
        /// Returns the paths saved under keys that start with <paramref name="startsWithKey"/>, by key, or null when
        /// there are none. A value saved by an earlier version of BYO may be a file's contents instead: see <see cref="IsSavedPath"/>.
        /// </summary>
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
        /// Saves the full path of <paramref name="path"/> under <paramref name="key"/>, replacing a file saved with that
        /// key. The file itself is not read or copied. Returns the full path that was saved, or null with an error when
        /// a setting or secret already uses the key.
        /// </summary>
        /// <param name="key">The key to save the path under.</param>
        /// <param name="path">The file's path. A relative path is resolved against the current directory.</param>
        public static string? Update(string key, string path)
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

            var fullPath = Path.GetFullPath(path);
            var files = StorageService.LoadDictionary(FilesFilePath);
            files[key] = fullPath;
            StorageService.SaveDictionary(FilesFilePath, files);

            return fullPath;
        }

        /// <summary>
        /// Deletes the key saved with exactly this name. The file on disk is not touched. Returns false, with an error,
        /// when there is none.
        /// </summary>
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
        /// Reads a text file the way saved files and <c>{{File:path}}</c> tokens do. Spaces and double quotes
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
