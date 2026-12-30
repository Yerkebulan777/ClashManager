using ClashManager.Helpers;
using ClashManager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace ClashManager.Tests
{
    public sealed class BackgroundRunTests : IDisposable
    {
        private readonly string _tempDir;

        public BackgroundRunTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "ClashManagerTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            foreach (string file in Directory.GetFiles(_tempDir, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_tempDir, true);
        }

        private string WriteTask(string commandText, string resultFilePath)
        {
            string path = Path.Combine(_tempDir, "task.xml");
            File.WriteAllText(path,
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><taskFile><commandId>7</commandId>"
                + $"<commandText>{commandText}</commandText><filePath>Z:\\Проект</filePath>"
                + $"<resultFilePath>{resultFilePath}</resultFilePath><options /></taskFile>");
            return path;
        }

        [Theory]
        [InlineData("CLASH")]
        [InlineData("clash")]
        public void Read_ReturnsPathsFromTaskFile(string commandText)
        {
            BackgroundTask task = BackgroundTask.Read(WriteTask(commandText, @"C:\Results\result.xml"));

            Assert.Equal(7, task.CommandId);
            Assert.Equal(@"Z:\Проект", task.FilePath);
            Assert.Equal(@"C:\Results\result.xml", task.ResultFilePath);
        }

        [Fact]
        public void Read_MissingResultPath_Throws()
        {
            Assert.Throws<InvalidDataException>(() => BackgroundTask.Read(WriteTask("CLASH", string.Empty)));
        }

        [Fact]
        public void Read_WrongCommand_Throws()
        {
            Assert.Throws<InvalidDataException>(() => BackgroundTask.Read(WriteTask("PDF", @"C:\Results\result.xml")));
        }

        [Fact]
        public void Write_KeepsSchemaElementOrder()
        {
            string path = Path.Combine(_tempDir, "result.xml");
            new BackgroundResult
            {
                Status = "done",
                WarningMessage = "w",
                OutputFiles = "report.xlsx",
                ExecutionTimeMilliseconds = 5,
                SummaryMessage = "s"
            }.Write(path);

            Assert.Equal(new[] { "status", "warningMessage", "outputFiles", "executionTimeMilliseconds", "summaryMessage" },
                XDocument.Load(path).Root.Elements().Select(element => element.Name.LocalName));
        }

        [Fact]
        public void Write_ControlCharactersInDetails_StillWritesFile()
        {
            string path = Path.Combine(_tempDir, "result.xml");

            BackgroundResult.Failed("Ошибка", "a\u0001b \U0001F600").Write(path);

            XElement root = XDocument.Load(path).Root;
            Assert.Equal("failed", root.Element("status").Value);
            Assert.Equal("Ошибка", root.Element("errorMessage").Value);
            Assert.Equal("ab \U0001F600", root.Element("errorDetails").Value);
        }

        [Fact]
        public void Write_ReplacesPreviousResultAndLeavesNoTemporaryFile()
        {
            string path = Path.Combine(_tempDir, "result.xml");
            BackgroundResult.Failed("старый").Write(path);

            BackgroundResult.Failed("новый").Write(path);

            Assert.Equal("новый", XDocument.Load(path).Root.Element("errorMessage").Value);
            Assert.Equal(new[] { path }, Directory.GetFiles(_tempDir));
        }

        [Fact]
        public void Finish_ReportsCollectedExportErrors()
        {
            BackgroundResult done = new BackgroundResult { Status = BackgroundResult.DoneStatus };
            Assert.Same(done, BackgroundClashRun.Finish(done, new List<string>(), new List<string>()));

            List<string> errors = new List<string> { "Высокая критичность: Excel занят" };
            done.WarningMessage = "NWC старше";

            BackgroundResult partial = BackgroundClashRun.Finish(done, new List<string> { "a.html" }, errors);

            Assert.Equal(BackgroundResult.DoneStatus, partial.Status);
            Assert.StartsWith("Часть отчётов не удалось сохранить.", partial.WarningMessage);
            Assert.Contains("Ошибки:" + Environment.NewLine + "Высокая критичность: Excel занят", partial.WarningMessage);
            Assert.EndsWith("\nNWC старше", partial.WarningMessage);
            Assert.DoesNotContain("a.html", partial.WarningMessage);

            Exception error = Assert.Throws<InvalidOperationException>(
                () => BackgroundClashRun.Finish(done, new List<string>(), errors));
            Assert.Equal("NWF сохранён. Высокая критичность: Excel занят", error.Message);
        }

        [Theory]
        [InlineData(ClashExportFormat.Html, true)]
        [InlineData(ClashExportFormat.Xml, false)]
        [InlineData(ClashExportFormat.ExcelOnly, false)]
        public void Read_RestoresSavedReportOptions(ClashExportFormat format, bool group)
        {
            string path = Path.Combine(_tempDir, "options.xml");
            new ClashRunOptions(format, group).Save(path);
            var restored = ClashRunOptions.Read(path);
            Assert.Equal(format, restored.Format);
            Assert.Equal(group, restored.GroupResults);
        }


        [Theory]
        [InlineData("A,B,C", "A", 2)]
        [InlineData("A,B", "A,B,New", 0)]
        [InlineData("A", "", 1)]
        [InlineData("", "A", 0)]
        public void CountDropped_CountsDocumentTestsWithoutMark(string existing, string marked, int expected)
        {
            var separator = new[] { ',' };
            Assert.Equal(expected, ClashTestSelection.CountDropped(
                existing.Split(separator, StringSplitOptions.RemoveEmptyEntries),
                new HashSet<string>(marked.Split(separator, StringSplitOptions.RemoveEmptyEntries))));
        }


        [Theory]
        [InlineData("Other", "A", true, "A,Other")]
        [InlineData("A,B,Other", "A", false, "B,Other")]
        [InlineData("Other", "A,B", true, "A,B,Other")]
        [InlineData("A,Other", "A,B", false, "Other")]
        public void Save_AppliesOnlyEditedTests(string saved, string changed, bool include, string expected)
        {
            string path = Path.Combine(_tempDir, "high.xml");
            ClashTestSelection.Update(path, names => names.UnionWith(saved.Split(',')));

            ClashTestSelection.Save(path, changed.Split(',').ToDictionary(name => name, name => include));

            Assert.True(ClashTestSelection.Read(path).SetEquals(expected.Split(',')));
        }


        [Theory]
        [InlineData("<selection><test>A")]
        [InlineData("<other />")]
        public void Save_DamagedFileNamesItAndStaysUntouched(string content)
        {
            string path = Path.Combine(_tempDir, "damaged.xml");
            File.WriteAllText(ClashTestSelection.GetPath(path), content);

            var error = Assert.Throws<InvalidDataException>(
                () => ClashTestSelection.Save(path, new Dictionary<string, bool> { { "A", true } }));

            Assert.Contains(ClashTestSelection.GetPath(path), error.Message);

            Assert.Equal(content, File.ReadAllText(ClashTestSelection.GetPath(path)));
        }


        [Theory]
        [InlineData("<exchange units='mm'><clashtest name='A'")]
        [InlineData("<exchange units='mm' />")]
        public void SaveTemplate_BrokenSourceKeepsWorkingTarget(string content)
        {
            string source = Path.Combine(_tempDir, "new.xml");
            string target = Path.Combine(_tempDir, "high.xml");
            const string working = "<exchange units='mm'><clashtest name='A'/></exchange>";
            File.WriteAllText(source, content);
            File.WriteAllText(target, working);

            Assert.ThrowsAny<Exception>(() => ClashTemplateStore.SaveTemplate(source, target));

            Assert.Equal(working, File.ReadAllText(target));
        }


        [Theory]
        [InlineData("B", true, true)]
        [InlineData("A", false, true)]
        [InlineData("A", true, false)]
        [InlineData("B", false, false)]
        public void Record_KeepsOnlyDifferencesFromSaved(string name, bool include, bool pending)
        {
            var saved = new HashSet<string> { "A" };
            var edits = new Dictionary<string, bool>();

            ClashTestSelection.Record(edits, saved, name, include);
            Assert.Equal(pending, edits.ContainsKey(name));

            // A click back to the saved state leaves nothing to save.
            ClashTestSelection.Record(edits, saved, name, saved.Contains(name));
            Assert.Empty(edits);
        }


        [Theory]
        [InlineData("A", "B")]
        [InlineData("Первый", "Второй")]
        public void Update_ConcurrentClicksPreserveBothNames(string first, string second)
        {
            string path = Path.Combine(_tempDir, "high.xml");
            System.Threading.Tasks.Parallel.Invoke(
                () => ClashTestSelection.Update(path, names => names.Add(first)),
                () => ClashTestSelection.Update(path, names => names.Add(second)));

            Assert.True(ClashTestSelection.Read(path).SetEquals(new[] { first, second }));
        }


        [Theory]
        [InlineData("A", "B")]
        [InlineData("Проверка & 1", "Проверка 2")]
        public void ReadSelections_RestoresOnlySavedNamesStillInTemplate(string selected, string added)
        {
            string path = Path.Combine(_tempDir, "high.xml");
            string other = Path.Combine(_tempDir, "medium.xml");
            ClashTestSelection.Update(path, names => names.UnionWith(new[] { selected, "Removed" }));
            new XElement("exchange", new XElement("clashtest", new XAttribute("name", selected)),
                new XElement("clashtest", new XAttribute("name", added))).Save(path);

            File.Copy(path, other);
            var warnings = new List<string>();
            var selection = Assert.Single(BackgroundClashRun.ReadSelections(new[] { path, other }, warnings));
            File.WriteAllText(path, "<exchange/>");
            ClashTestSelection.Update(path, names => names.Clear());
            Assert.Equal(path, selection.Path);
            Assert.Equal(selected, Assert.Single(selection.Included));
            Assert.Single(ClashExchangeXml.ReadTemplateTests(selection.Root, selection.Included));
            Assert.Single(warnings);
            Assert.Empty(ClashTestSelection.Read(other));
        }


        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ReadSelections_NoSavedChecksStopsRun(bool cleared)
        {
            string path = Path.Combine(_tempDir, "high.xml");
            File.WriteAllText(path, "<exchange><clashtest name='A'/></exchange>");
            if (cleared)
            {
                ClashTestSelection.Update(path, names => names.Add("A"));
                ClashTestSelection.Update(path, names => names.Clear());
            }

            Assert.Throws<InvalidOperationException>(() =>
                BackgroundClashRun.ReadSelections(new[] { path }, new List<string>()));
        }


        [Fact]
        public void SelectTemplates_TakesHighAndMediumOnly()
        {
            string[] files = { @"C:\T\Мой.xml", @"C:\T\Настройки_Средняя_критичность_1.xml", @"C:\T\Настройки_Высокая_критичность_1.xml" };

            Assert.Equal(new[] { files[2], files[1] }, BackgroundClashRun.SelectTemplates(files));
        }

        [Fact]
        public void SelectTemplates_MissingTemplate_Throws()
        {
            FileNotFoundException error = Assert.Throws<FileNotFoundException>(
                () => BackgroundClashRun.SelectTemplates(new[] { @"C:\T\Высокая_критичность.xml" }));

            Assert.Contains("Средняя_критичность", error.Message);
        }

        [Fact]
        public void Run_WithoutProjectFolder_Throws()
        {
            Exception error = Assert.Throws<InvalidOperationException>(() => BackgroundClashRun.Run(_tempDir));

            Assert.Contains("01_PROJECT", error.Message);
        }

        [Fact]
        public void Run_WithoutModels_Throws()
        {
            Directory.CreateDirectory(Path.Combine(_tempDir, "01_PROJECT"));

            Exception error = Assert.Throws<InvalidOperationException>(() => BackgroundClashRun.Run(_tempDir));

            Assert.Contains("NWC", error.Message);
        }

        [Fact]
        public void Run_ReadOnlyNwf_ThrowsAndKeepsFile()
        {
            string models = Path.Combine(_tempDir, "01_PROJECT", "III_1_AS", "05_NWC");
            Directory.CreateDirectory(models);
            File.WriteAllText(Path.Combine(models, "3240_01_03_S1_AR_01_M3.nwc"), "m");
            string nwf = Path.Combine(_tempDir, "01_PROJECT", "X_BIM", "3240_00_M3.nwf");
            Directory.CreateDirectory(Path.GetDirectoryName(nwf));
            File.WriteAllText(nwf, "work");
            File.SetAttributes(nwf, FileAttributes.ReadOnly);

            Exception error = Assert.Throws<InvalidOperationException>(() => BackgroundClashRun.Run(_tempDir));

            Assert.Contains("занят", error.Message);
            Assert.Equal("work", File.ReadAllText(nwf));
        }

        [Fact]
        public void Run_PartialSelection_NamesNwfFromSelectedModelsNotWholeProject()
        {
            string arDir = Path.Combine(_tempDir, "01_PROJECT", "III_1_AS", "05_NWC");
            string ovDir = Path.Combine(_tempDir, "01_PROJECT", "III_3_OV", "05_NWC");
            Directory.CreateDirectory(arDir);
            Directory.CreateDirectory(ovDir);
            File.WriteAllText(Path.Combine(arDir, "3343_01_01_S1_AR01_01_M3.nwc"), "m");
            File.WriteAllText(Path.Combine(arDir, "3343_01_01_S2_AR01_01_M3.nwc"), "m");
            File.WriteAllText(Path.Combine(ovDir, "3343_01_01_S1_OV01_01_M3.nwc"), "m");
            File.WriteAllText(Path.Combine(arDir, "3285_01_02_S9_AR01_01_M3.nwc"), "m");
            File.WriteAllText(Path.Combine(ovDir, "3285_02_03_P2_OV01_01_M3.nwc"), "m");

            string xBim = Path.Combine(_tempDir, "01_PROJECT", "X_BIM");
            Directory.CreateDirectory(xBim);
            string stage1Nwf = Path.Combine(xBim, "3343_00_M3.nwf");
            string stage2Nwf = Path.Combine(xBim, "3285_00_M3.nwf");
            File.WriteAllText(stage1Nwf, "stage1");
            File.WriteAllText(stage2Nwf, "stage2");
            File.SetAttributes(stage2Nwf, FileAttributes.ReadOnly);

            Exception error = Assert.Throws<InvalidOperationException>(() =>
                BackgroundClashRun.Run(_tempDir, new[] { "3285_01_02_S9_AR01_01_M3", "3285_02_03_P2_OV01_01_M3" }));

            Assert.Contains("занят", error.Message);
            Assert.Contains("3285_00_M3.nwf", error.Message);
            Assert.Equal("stage1", File.ReadAllText(stage1Nwf));
            Assert.Equal("stage2", File.ReadAllText(stage2Nwf));
        }

        [Fact]
        public void SelectModels_PreservesDiscoveryOrderAndDeduplicates()
        {
            string[] models = { @"C:\P\AS\05_NWC\S1_AR.nwc", @"C:\P\KJ\05_NWC\S1_KJ.nwc", @"C:\P\OV\05_NWC\S1_OV.nwc" };

            IReadOnlyList<string> selected = BackgroundClashRun.SelectModels(models, new[] { "S1_OV", "s1_ar", "S1_OV" });

            Assert.Equal(new[] { models[0], models[2] }, selected);
        }

        [Theory]
        [InlineData("<options />", null)]
        [InlineData("<options><modelNames><modelName>a</modelName><modelName>b</modelName></modelNames></options>", "a,b")]
        [InlineData("<options><modelNames /></options>", "")]
        public void Read_ModelNames_TellNoListFromAnEmptyOne(string options, string expected)
        {
            string path = WriteTask("CLASH", @"C:\Results\result.xml");
            File.WriteAllText(path, File.ReadAllText(path).Replace("<options />", options));

            string[] names = BackgroundTask.Read(path).Options.ModelNames;

            Assert.Equal(expected, names == null ? null : string.Join(",", names));
        }

        [Fact]
        public void SelectModels_MatchesNamesWithoutExtension()
        {
            string[] models = { @"C:\P\AS\05_NWC\S1_AR.nwc", @"C:\P\KJ\05_NWC\S1_KJ.nwc", @"C:\P\KJ\05_NWC\S1_KJ_2.nwc" };

            Assert.Equal(models, BackgroundClashRun.SelectModels(models, null));
            Assert.Equal(new[] { models[1] }, BackgroundClashRun.SelectModels(models, new[] { "s1_kj" }));
        }

        [Fact]
        public void SelectModels_ReportsNamesWithoutNwcAndEmptyList()
        {
            string[] models = { @"C:\P\AS\05_NWC\S1_AR.nwc" };

            Exception error = Assert.Throws<InvalidOperationException>(
                () => BackgroundClashRun.SelectModels(models, new[] { "S1_AR", "S1_OV" }));
            Assert.Contains("S1_OV", error.Message);
            Assert.DoesNotContain("S1_AR", error.Message);
            Assert.Throws<InvalidOperationException>(() => BackgroundClashRun.SelectModels(models, new string[0]));
        }
    }
}
