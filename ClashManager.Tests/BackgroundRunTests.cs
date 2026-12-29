using ClashManager.Helpers;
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
