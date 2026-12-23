using System;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Serialization;

namespace ClashManager.Helpers
{
    // The TaskFile that TelegramBot.Worker writes (TelegramBot/Docs/BimContract/TaskFile.schema.xsd).
    [XmlRoot("taskFile")]
    public sealed class BackgroundTask
    {
        private const string ClashCommand = "CLASH";

        [XmlElement("commandId")]
        public int CommandId { get; set; }

        [XmlElement("commandText")]
        public string CommandText { get; set; }

        [XmlElement("filePath")]
        public string FilePath { get; set; }

        [XmlElement("resultFilePath")]
        public string ResultFilePath { get; set; }

        [XmlElement("options")]
        public BackgroundTaskOptions Options { get; set; }

        // Throws when the file is unreadable or is not a clash task.
        public static BackgroundTask Read(string path)
        {
            BackgroundTask task;
            using (StreamReader reader = File.OpenText(path))
            {
                task = (BackgroundTask)new XmlSerializer(typeof(BackgroundTask)).Deserialize(reader);
            }

            if (!string.Equals(task.CommandText, ClashCommand, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Неизвестная команда «{task.CommandText}» в файле задания.");
            }

            if (string.IsNullOrWhiteSpace(task.FilePath) || string.IsNullOrWhiteSpace(task.ResultFilePath))
            {
                throw new InvalidDataException("В файле задания не указан путь к проекту или к файлу результата.");
            }

            return task;
        }
    }


    public sealed class BackgroundTaskOptions
    {
        // Names without an extension, the same for an RVT and its NWC; null means the whole project.
        [XmlArray("modelNames")]
        [XmlArrayItem("modelName")]
        public string[] ModelNames { get; set; }
    }


    // The ResultFile that the worker reads back; its schema fixes the order of the elements.
    [XmlRoot("resultFile")]
    public sealed class BackgroundResult
    {
        public const string DoneStatus = "done";
        public const string FailedStatus = "failed";

        [XmlElement("status", Order = 0)]
        public string Status { get; set; }

        [XmlElement("errorMessage", Order = 1)]
        public string ErrorMessage { get; set; }

        [XmlElement("warningMessage", Order = 2)]
        public string WarningMessage { get; set; }

        [XmlElement("errorDetails", Order = 3)]
        public string ErrorDetails { get; set; }

        [XmlElement("outputFiles", Order = 4)]
        public string OutputFiles { get; set; }

        [XmlElement("executionTimeMilliseconds", Order = 5)]
        public long ExecutionTimeMilliseconds { get; set; }

        [XmlElement("summaryMessage", Order = 6)]
        public string SummaryMessage { get; set; }

        public static BackgroundResult Failed(string message, string details = null)
        {
            return new BackgroundResult { Status = FailedStatus, ErrorMessage = message, ErrorDetails = details };
        }

        public void Write(string path)
        {
            BackgroundResult clean = new BackgroundResult
            {
                Status = Status,
                ErrorMessage = RemoveInvalidXmlCharacters(ErrorMessage),
                WarningMessage = RemoveInvalidXmlCharacters(WarningMessage),
                ErrorDetails = RemoveInvalidXmlCharacters(ErrorDetails),
                OutputFiles = OutputFiles,
                ExecutionTimeMilliseconds = ExecutionTimeMilliseconds,
                SummaryMessage = RemoveInvalidXmlCharacters(SummaryMessage)
            };
            XmlSerializerNamespaces noNamespaces = new XmlSerializerNamespaces(new[] { XmlQualifiedName.Empty });
            FileWriteHelper.WriteAtomically(path,
                output => new XmlSerializer(typeof(BackgroundResult)).Serialize(output, clean, noNamespaces));
        }

        // An exception text can hold characters XML forbids; they must not cost the bot the whole result.
        private static string RemoveInvalidXmlCharacters(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            StringBuilder builder = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (XmlConvert.IsXmlChar(text[i]))
                {
                    builder.Append(text[i]);
                }
                else if (i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], text[i]))
                {
                    builder.Append(text[i]).Append(text[++i]);
                }
            }

            return builder.ToString();
        }
    }
}
