using SoftwareWorker.BYO.SDK.Constants;
using SoftwareWorker.BYO.SDK.Model;
using System.Text;
using System.Text.Json;

namespace SoftwareWorker.BYO.SDK.Services
{
    /// <summary>
    /// Reads, manages, and installs Agent Skills in the standard directory-based SKILL.md format.
    /// </summary>
    public static partial class SkillService
    {
        private const string SkillFileName = "SKILL.md";
        private const int MaximumNameLength = 64;
        private const int MaximumDescriptionLength = 1024;

        public static string SkillsDirectoryPath { get; set; } = SystemConstants.STORAGE_SKILLS_DIRECTORY;

        /// <summary>Gets all skills in the configured skills directory.</summary>
        public static List<AiSkill> GetList()
        {
            if (!Directory.Exists(SkillsDirectoryPath))
            {
                return [];
            }

            return Directory.GetDirectories(SkillsDirectoryPath)
                .Select(ReadSkill)
                .OrderBy(skill => skill.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Gets a skill by its name, or null if it is not installed.</summary>
        public static AiSkill? GetByName(string name)
        {
            ValidateName(name);
            var directoryPath = FindDirectory(name);
            return directoryPath == null ? null : ReadSkill(directoryPath);
        }

        /// <summary>Creates a skill directory and its SKILL.md file.</summary>
        public static AiSkill Create(string name, string description, string instructions)
        {
            Validate(name, description, instructions);
            Directory.CreateDirectory(SkillsDirectoryPath);
            if (FindDirectory(name) != null)
            {
                throw new InvalidOperationException($"AI skill '{name}' already exists.");
            }

            var directoryPath = Path.Combine(SkillsDirectoryPath, name);
            Directory.CreateDirectory(directoryPath);
            WriteSkillFile(directoryPath, name, description, instructions);
            return ReadSkill(directoryPath);
        }

        /// <summary>Updates a skill's metadata and instructions without changing its supporting files.</summary>
        public static AiSkill Update(string name, string description, string instructions)
        {
            Validate(name, description, instructions);
            var directoryPath = FindDirectory(name)
                ?? throw new KeyNotFoundException($"AI skill '{name}' was not found.");
            WriteSkillFile(directoryPath, name, description, instructions);
            return ReadSkill(directoryPath);
        }

        /// <summary>Deletes a skill directory, including any supporting files, or throws if it is not found.</summary>
        public static void Delete(string name)
        {
            ValidateName(name);
            var directoryPath = FindDirectory(name)
                ?? throw new KeyNotFoundException($"AI skill '{name}' was not found.");
            Directory.Delete(directoryPath, recursive: true);
        }

        private static string? FindDirectory(string name)
        {
            if (!Directory.Exists(SkillsDirectoryPath))
            {
                return null;
            }

            return Directory.GetDirectories(SkillsDirectoryPath)
                .FirstOrDefault(path => string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase));
        }

        private static AiSkill ReadSkill(string directoryPath)
        {
            var skillFilePath = Path.Combine(directoryPath, SkillFileName);
            if (!File.Exists(skillFilePath))
            {
                throw new InvalidDataException($"AI skill directory '{Path.GetFileName(directoryPath)}' does not contain a {SkillFileName} file.");
            }

            var content = File.ReadAllText(skillFilePath, Encoding.UTF8);
            var lines = content.Split('\n');
            if (lines.Length < 3 || lines[0].TrimEnd('\r') != "---")
            {
                throw new InvalidDataException($"AI skill '{Path.GetFileName(directoryPath)}' has invalid {SkillFileName} frontmatter.");
            }

            var endFrontmatter = Array.FindIndex(lines, 1, line => line.TrimEnd('\r') == "---");
            if (endFrontmatter < 0)
            {
                throw new InvalidDataException($"AI skill '{Path.GetFileName(directoryPath)}' has unterminated {SkillFileName} frontmatter.");
            }

            string? name = null;
            string? description = null;
            for (var index = 1; index < endFrontmatter; index++)
            {
                var line = lines[index].TrimEnd('\r');
                if (line.Length == 0 || char.IsWhiteSpace(line[0]) || line.StartsWith('#'))
                {
                    continue;
                }

                var separator = line.IndexOf(':');
                if (separator <= 0)
                {
                    continue;
                }

                var key = line[..separator].Trim();
                var value = ParseScalar(line[(separator + 1)..].Trim());
                if (key.Equals("name", StringComparison.Ordinal))
                {
                    name = value;
                }
                else if (key.Equals("description", StringComparison.Ordinal))
                {
                    description = value;
                }
            }

            var directoryName = Path.GetFileName(directoryPath);
            if (name == null || description == null || !string.Equals(name, directoryName, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"AI skill '{directoryName}' must have matching name and description fields in its {SkillFileName} frontmatter.");
            }

            try
            {
                Validate(name, description, string.Empty);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException($"AI skill '{directoryName}' has invalid metadata in its {SkillFileName} frontmatter.", exception);
            }

            var instructions = string.Join('\n', lines.Skip(endFrontmatter + 1));
            return new AiSkill
            {
                Name = name,
                Description = description,
                Instructions = instructions,
                DirectoryPath = directoryPath
            };
        }

        private static string ParseScalar(string value)
        {
            if (value.StartsWith('"'))
            {
                try
                {
                    return JsonSerializer.Deserialize<string>(value)
                        ?? throw new JsonException("A YAML scalar must not be null.");
                }
                catch (JsonException exception)
                {
                    throw new InvalidDataException("AI skill frontmatter contains an invalid quoted scalar.", exception);
                }
            }

            if (value.StartsWith('\''))
            {
                if (value.Length < 2 || value[^1] != '\'')
                {
                    throw new InvalidDataException("AI skill frontmatter contains an unterminated quoted scalar.");
                }

                return value[1..^1].Replace("''", "'", StringComparison.Ordinal);
            }

            return value;
        }

        private static void WriteSkillFile(string directoryPath, string name, string description, string instructions)
        {
            var frontmatter = $"---\nname: {name}\ndescription: {JsonSerializer.Serialize(description)}\n---\n";
            File.WriteAllText(Path.Combine(directoryPath, SkillFileName), frontmatter + instructions, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        private static void Validate(string name, string description, string instructions)
        {
            ValidateName(name);
            ArgumentException.ThrowIfNullOrWhiteSpace(description);
            ArgumentNullException.ThrowIfNull(instructions);
            if (description.Length > MaximumDescriptionLength)
            {
                throw new ArgumentException($"An AI skill description cannot exceed {MaximumDescriptionLength} characters.", nameof(description));
            }
        }

        private static void ValidateName(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (name.Length > MaximumNameLength ||
                name.Any(character => char.IsAsciiLetter(character) && !char.IsLower(character)) ||
                !char.IsAsciiLetterOrDigit(name[0]) ||
                !char.IsAsciiLetterOrDigit(name[^1]) ||
                name.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-') ||
                name.Contains("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"AI skill names must be 1-{MaximumNameLength} lowercase letters, digits, or single hyphens, and start and end with a letter or digit.", nameof(name));
            }
        }
    }
}
