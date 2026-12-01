using Autodesk.Navisworks.Api;
using Microsoft.Win32;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using NavisApplication = Autodesk.Navisworks.Api.Application;
using Path = System.IO.Path;
using SaveFileDialog = System.Windows.Forms.SaveFileDialog;


namespace ClashManager.Helpers
{
    public static class PathHelper
    {
        private static readonly Regex FileNamePattern = new Regex(
            @"^(?=.{10,50}$)[^\s.~][^_\- ]*[_\- ].+$",
            RegexOptions.Compiled);

        private static readonly Regex SectionLettersPattern = new Regex(
            @"[\p{L}]+$",
            RegexOptions.Compiled);

        private static readonly Dictionary<string, Discipline> disciplinesBySection = new Dictionary<string, Discipline>(StringComparer.OrdinalIgnoreCase)
        {
            ["AR"] = Discipline.Architecture,
            ["AS"] = Discipline.Architecture,
            ["APT"] = Discipline.Architecture,
            ["KJ"] = Discipline.StructuralDesign,
            ["KR"] = Discipline.StructuralDesign,
            ["KG"] = Discipline.StructuralDesign,
            ["SS"] = Discipline.LowVoltageSystems,
            ["PS"] = Discipline.LowVoltageSystems,
            ["EM"] = Discipline.ElectricalSystems,
            ["EOM"] = Discipline.ElectricalSystems,
            ["OV"] = Discipline.HeatingVentilation,
            ["VK"] = Discipline.PlumbingSystems,
            ["OViK"] = Discipline.HVACSystems
        };


        public static bool IsPath(string inputPath)
        {
            if (string.IsNullOrEmpty(inputPath))
            {
                return false;
            }

            if (0 <= inputPath.IndexOfAny(Path.GetInvalidPathChars()))
            {
                return false;
            }

            return true;
        }


        public static string GetUNCPath(string inputPath)
        {
            if (string.IsNullOrEmpty(inputPath))
            {
                return inputPath;
            }

            inputPath = Path.GetFullPath(inputPath);
            if (inputPath.Length >= 2 && inputPath[1] == ':')
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey("Network\\" + inputPath[0]))
                {
                    object value = key?.GetValue("RemotePath");

                    if (value is string rootPath)
                    {
                        string result = rootPath + inputPath.Remove(0, 2);

                        if (Path.IsPathRooted(result))
                        {
                            inputPath = result;
                        }
                    }
                }
            }

            return inputPath;
        }


        public static void CreateDirectoryIfNotExists(string filePath)
        {
            string directoryPath = Path.GetDirectoryName(filePath);
            DirectoryInfo directoryInfo = new DirectoryInfo(directoryPath);

            if (!directoryInfo.Exists)
            {
                directoryInfo.Create();
            }
        }


        public static void SaveAsemblyAsNWF(string projectPath, List<string> fileNames)
        {
            if (Directory.Exists(projectPath))
            {
                string saveFileName = $"{FileNameHelper.GetCommonName(fileNames)}_00_M3";
                string saveDialogFilter = "Navisworks File Set | *.nwf | Navisworks Document | *.nwd";
                string saveDirectory = Path.Combine(projectPath, "X_BIM");

                if (!Directory.Exists(saveDirectory))
                {
                    _ = Directory.CreateDirectory(saveDirectory);
                }

                using (SaveFileDialog saveNavisFileDialog = new SaveFileDialog
                {
                    Filter = saveDialogFilter,
                    Title = "Save Navisworks File to...",
                    InitialDirectory = saveDirectory,
                    FileName = saveFileName
                })
                {
                    IWin32Window owner = NavisApplication.Gui.MainWindow;
                    if (saveNavisFileDialog.ShowDialog(owner) == DialogResult.OK)
                    {
                        try
                        {
                            Document activeDocument = NavisApplication.ActiveDocument;
                            if (activeDocument == null)
                            {
                                throw new InvalidOperationException("Нет активного документа Navisworks для сохранения.");
                            }

                            activeDocument.SaveFile(saveNavisFileDialog.FileName);
                        }
                        catch (Exception ex)
                        {
                            _ = MessageBox.Show(owner, $"Error: {ex.Message}\n{ex.InnerException}");
                        }
                    }
                }
            }
        }


        public static string GetPathFromRoot(string filePath, string searchName)
        {
            StringComparison compr = StringComparison.OrdinalIgnoreCase;

            DirectoryInfo dirInfo = new DirectoryInfo(filePath);

            if (dirInfo.Name.EndsWith(searchName, compr))
            {
                return dirInfo.FullName;
            }

            while (dirInfo != null)
            {
                dirInfo = dirInfo.Parent;

                if (dirInfo != null)
                {
                    string dirName = dirInfo.Name;

                    if (dirName.EndsWith(searchName, compr))
                    {
                        return dirInfo.FullName;
                    }
                }
            }

            return null;
        }


        public static List<FileInfo> GetInfoList(string projectPath, string dirName, string extension)
        {
            List<FileInfo> result = new List<FileInfo>(10);

            if (!string.IsNullOrEmpty(projectPath))
            {
                foreach (string tempPath in Directory.EnumerateDirectories(projectPath).OrderBy(dp => dp))
                {
                    IEnumerable<string> matchingDirs = Directory.EnumerateDirectories(tempPath)
                        .Where(subDir => Path.GetFileName(subDir).Contains(dirName))
                        .OrderBy(dp => dp);

                    foreach (string subDir in matchingDirs)
                    {
                        foreach (string filepath in Directory.EnumerateFiles(subDir, extension))
                        {
                            string fileName = Path.GetFileName(filepath);
                            Debug.WriteLine(fileName);

                            if (FileNamePattern.IsMatch(fileName))
                            {
                                result.Add(new FileInfo(filepath));
                            }
                        }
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
                if (disciplinesBySection.TryGetValue(section, out Discipline discipline))
                {
                    return discipline;
                }
            }

            return Discipline.Undefined;
        }

    }
}
