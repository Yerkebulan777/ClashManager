using ClashManager.Helpers;
using System;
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
    }
}
