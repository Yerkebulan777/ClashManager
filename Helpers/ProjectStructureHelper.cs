using ClashManager.Logging;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ClashManager.Helpers
{
    public static class ProjectStructureHelper
    {
        public const string RequiredProjectFolderName = "01_PROJECT";
        public const string SelectProjectFolderDescription = "Выберите главную папку проекта (с подпапкой \"" + RequiredProjectFolderName + "\")";
        public const string SelectProjectFolderToolTip = "Выбрать главную папку проекта (с подпапкой " + RequiredProjectFolderName + ")";
        public const string MissingRequiredFolderMessage = "Выберите главную папку проекта, содержащую обязательную подпапку \"" + RequiredProjectFolderName + "\".";

        private static readonly string[] IgnoredFolderNames = { "АРХИВ", "ARCHIVE", "URNA", "LINKS" };

        private static readonly Regex SectionLettersPattern = new Regex(@"[\p{L}]+$");

        private static readonly Regex FileTokenLettersPattern = new Regex(@"^([\p{L}]+)\d*$");

        private static readonly char[] FileTokenSeparators = { '_', '-', ' ', '.', '(', ')', '[', ']', '–', '—', '‑' };

        private static readonly Dictionary<string, Discipline> DisciplinesBySection = new Dictionary<string, Discipline>(StringComparer.OrdinalIgnoreCase)
        {
            ["AR"] = Discipline.Architecture,
            ["AS"] = Discipline.Architecture,
            ["АР"] = Discipline.Architecture,
            ["АС"] = Discipline.Architecture,
            ["APT"] = Discipline.FireSuppressionSystems,
            ["АПТ"] = Discipline.FireSuppressionSystems,
            ["KJ"] = Discipline.StructuralDesign,
            ["KR"] = Discipline.StructuralDesign,
            ["KG"] = Discipline.StructuralDesign,
            ["КЖ"] = Discipline.StructuralDesign,
            ["КР"] = Discipline.StructuralDesign,
            ["КГ"] = Discipline.StructuralDesign,
            ["SS"] = Discipline.CommunicationSystems,
            ["СС"] = Discipline.CommunicationSystems,
            ["PS"] = Discipline.FireAlarmSystems,
            ["ПС"] = Discipline.FireAlarmSystems,
            ["EM"] = Discipline.ElectricalSystems,
            ["EOM"] = Discipline.ElectricalSystems,
            ["ЭМ"] = Discipline.ElectricalSystems,
            ["ЭОМ"] = Discipline.ElectricalSystems,
            ["OV"] = Discipline.HeatingVentilation,
            ["ОВ"] = Discipline.HeatingVentilation,
            ["VK"] = Discipline.PlumbingSystems,
            ["ВК"] = Discipline.PlumbingSystems,
            ["OViK"] = Discipline.HVACSystems,
            ["ОВиК"] = Discipline.HVACSystems
        };

        public static bool HasRequiredProjectFolder(string projectPath)
        {
            return TryGetProjectContentRoot(projectPath, out _);
        }

        public static bool TryGetProjectContentRoot(string projectPath, out string projectRoot)
        {
            if (string.IsNullOrWhiteSpace(projectPath))
            {
                projectRoot = null;
                return false;
            }

            projectRoot = Path.Combine(projectPath, RequiredProjectFolderName);
            return Directory.Exists(projectRoot);
        }

        public static List<FileInfo> GetInfoList(string projectPath, string dirName, string extension)
        {
            List<FileInfo> result = new List<FileInfo>(10);

            if (!TryGetProjectContentRoot(projectPath, out string projectRoot)
                || string.IsNullOrEmpty(dirName)
                || string.IsNullOrEmpty(extension))
            {
                return result;
            }

            string requiredExtension = extension.StartsWith("*.", StringComparison.Ordinal)
                ? extension.Substring(1)
                : null;

            foreach (string targetDir in FindTargetDirectories(projectRoot, dirName))
            {
                foreach (string filepath in EnumerateFilesInActiveTree(targetDir, extension, requiredExtension))
                {
                    string fileName = Path.GetFileName(filepath);
                    if (IsValidModelFileName(fileName))
                    {
                        LogManager.Info(nameof(ProjectStructureHelper), $"Discovered model file: '{fileName}' ({filepath})");
                        result.Add(new FileInfo(filepath));
                    }
                    else
                    {
                        LogManager.Warn(nameof(ProjectStructureHelper), $"Skipped invalid model file name: '{fileName}' ({filepath})");
                    }
                }
            }

            return result;
        }

        internal static Discipline GetModelDiscipline(string filePath)
        {
            for (string directory = string.IsNullOrEmpty(filePath) ? null : Path.GetDirectoryName(filePath);
                !string.IsNullOrEmpty(directory);
                directory = Path.GetDirectoryName(directory))
            {
                string folderName = Path.GetFileName(directory);
                if (string.IsNullOrEmpty(folderName))
                {
                    break;
                }

                string section = SectionLettersPattern.Match(folderName).Value;
                if (DisciplinesBySection.TryGetValue(section, out Discipline discipline))
                {
                    return discipline;
                }
            }

            return Discipline.Undefined;
        }

        // Naming and discipline detection must agree on file name boundaries.
        internal static string[] SplitFileTokens(string stem) =>
            stem.Split(FileTokenSeparators, StringSplitOptions.RemoveEmptyEntries);


        // Only a complete section code ends the project prefix. Mixed codes can identify a building.
        internal static bool IsDisciplineSection(string segment) => DisciplinesBySection.ContainsKey(segment);


        internal static Discipline GetDisciplineFromFileName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return Discipline.Undefined;
            }

            string[] tokens = SplitFileTokens(fileName);
            foreach (string token in tokens)
            {
                Match match = FileTokenLettersPattern.Match(token);
                if (match.Success && DisciplinesBySection.TryGetValue(match.Groups[1].Value, out Discipline discipline))
                {
                    return discipline;
                }
            }

            return Discipline.Undefined;
        }

        internal static Discipline ResolveModelDiscipline(string rawSourcePath, string fileName)
        {
            if (!string.IsNullOrWhiteSpace(rawSourcePath))
            {
                try
                {
                    Discipline fromPath = GetModelDiscipline(rawSourcePath);
                    if (fromPath != Discipline.Undefined)
                    {
                        return fromPath;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
                {
                }
            }

            return GetDisciplineFromFileName(fileName);
        }

        private static IEnumerable<string> FindTargetDirectories(string projectRoot, string dirName)
        {
            foreach (string sectionDir in SafeEnumerate(() => Directory.EnumerateDirectories(projectRoot))
                .Where(dir => !IsIgnoredDirectory(dir))
                .OrderBy(dp => dp, StringComparer.OrdinalIgnoreCase))
            {
                foreach (string subDir in SafeEnumerate(() => Directory.EnumerateDirectories(sectionDir))
                    .Where(dir => !IsIgnoredDirectory(dir)
                        && Path.GetFileName(dir).EndsWith(dirName, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(dp => dp, StringComparer.OrdinalIgnoreCase))
                {
                    yield return subDir;
                }
            }
        }

        private static IEnumerable<string> EnumerateFilesInActiveTree(string rootDir, string searchPattern, string requiredExtension)
        {
            Stack<string> pending = new Stack<string>();
            pending.Push(rootDir);

            while (pending.Count > 0)
            {
                string currentDir = pending.Pop();
                foreach (string filePath in SafeEnumerate(() => Directory.EnumerateFiles(currentDir, searchPattern))
                    .OrderBy(fp => fp, StringComparer.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(requiredExtension)
                        || string.Equals(Path.GetExtension(filePath), requiredExtension, StringComparison.OrdinalIgnoreCase))
                    {
                        yield return filePath;
                    }
                }

                foreach (string childDir in SafeEnumerate(() => Directory.EnumerateDirectories(currentDir))
                    .Where(dir => !IsIgnoredDirectory(dir))
                    .OrderByDescending(dp => dp, StringComparer.OrdinalIgnoreCase))
                {
                    pending.Push(childDir);
                }
            }
        }

        private static bool IsIgnoredDirectory(string directoryPath)
        {
            string name = Path.GetFileName(directoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(name)
                || name.StartsWith("#", StringComparison.Ordinal)
                || name.StartsWith(".", StringComparison.Ordinal))
            {
                return true;
            }

            return IgnoredFolderNames.Any(ignored => string.Equals(name, ignored, StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsValidModelFileName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)
                || char.IsWhiteSpace(fileName[0])
                || fileName.StartsWith("~", StringComparison.Ordinal)
                || fileName.StartsWith(".", StringComparison.Ordinal))
            {
                return false;
            }

            return !string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(fileName));
        }

        private static IEnumerable<string> SafeEnumerate(Func<IEnumerable<string>> enumerate)
        {
            try
            {
                return enumerate();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
            {
                LogManager.Warn(nameof(ProjectStructureHelper), "Directory or file enumeration failed.", ex);
                return Enumerable.Empty<string>();
            }
        }
    }
}
