using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;

namespace ClashManager.Helpers
{
    // A separate file keeps user choices independent of XML replacement and Navisworks test IDs.
    internal static class ClashTestSelection
    {
        public static string GetPath(string templatePath)
        {
            return templatePath.Length == 0
                ? Path.Combine(ClashTemplateStore.TemplatesDirectory, "Disciplines.selection")
                : templatePath + ".selection";
        }


        // The discipline rebuild deletes every test and creates only the marked ones: these will not come back.
        public static int CountDropped(IEnumerable<string> documentTests, ICollection<string> marked)
        {
            return documentTests.Count(name => !marked.Contains(name));
        }


        // An edit that returns a test to its saved state is no longer an unsaved change.
        public static void Record(IDictionary<string, bool> edits, ICollection<string> saved, string name, bool include)
        {
            if (saved.Contains(name) == include)
            {
                edits.Remove(name);
            }
            else
            {
                edits[name] = include;
            }
        }


        // Turns a saved set of marks into the one the user sees or is about to save.
        public static void Apply(HashSet<string> marked, IDictionary<string, bool> edits)
        {
            foreach (KeyValuePair<string, bool> edit in edits)
            {
                if (edit.Value)
                {
                    marked.Add(edit.Key);
                }
                else
                {
                    marked.Remove(edit.Key);
                }
            }
        }


        // Only the edited tests change: marks saved for tests of other models stay.
        public static HashSet<string> Save(string templatePath, IDictionary<string, bool> edits)
        {
            return Update(templatePath, names => Apply(names, edits));
        }


        // Missing and explicitly empty selections both mean that no tests may run.
        public static HashSet<string> Read(string templatePath)
        {
            string path = GetPath(templatePath);
            var names = new HashSet<string>(StringComparer.Ordinal);
            XElement root;
            try
            {
                root = XmlHelper.LoadShared(path);
            }
            catch (System.Xml.XmlException ex)
            {
                // The parser message does not say which file to repair.
                throw new InvalidDataException($"Некорректный список выбранных проверок: {path}", ex);
            }
            catch (FileNotFoundException)
            {
                return names;
            }
            catch (DirectoryNotFoundException)
            {
                return names;
            }

            if (root.Name != "selection" || root.Elements().Any(element => element.Name != "test"
                || string.IsNullOrWhiteSpace(element.Value) || !names.Add(element.Value)))
            {
                throw new InvalidDataException($"Некорректный список выбранных проверок: {path}");
            }

            return names;
        }


        // Serialize edits across Navisworks windows. A click must start from the latest file.
        public static HashSet<string> Update(string templatePath, Action<HashSet<string>> edit)
        {
            using (var mutex = new Mutex(false, @"Local\ClashManager.TestSelection"))
            {
                try
                {
                    if (!mutex.WaitOne(TimeSpan.FromSeconds(2)))
                    {
                        throw new IOException("Список проверок занят. Повторите сохранение.");
                    }
                }
                catch (AbandonedMutexException)
                {
                    // The previous editor exited. The atomic file still contains a complete selection.
                }

                try
                {
                    HashSet<string> names = Read(templatePath);
                    edit(names);
                    var root = new XElement("selection", names.OrderBy(name => name, StringComparer.Ordinal)
                        .Select(name => new XElement("test", name)));
                    FileWriteHelper.WriteAtomically(GetPath(templatePath), output => root.Save(output));
                    return names;
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }
        }
    }
}
