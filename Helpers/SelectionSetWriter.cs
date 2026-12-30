using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.DocumentParts;
using ClashManager.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace ClashManager.Helpers
{
    // The search tab and the XML import write a set the same way, keeping the links of clash tests to it.
    internal static class SelectionSetWriter
    {
        // matches: root indices of the same name, the first one keeps its place; stale: older entries to drop.
        // What was removed comes back if a step fails.
        public static void Replace(Document document, SavedItem set, List<int> matches, List<int> stale)
        {
            var timer = Stopwatch.StartNew();
            var sets = document.SelectionSets;
            var doomed = matches.Skip(1).Concat(stale).OrderByDescending(index => index).ToList();
            var removed = new Stack<(int Index, SavedItem Copy)>();
            var tests = new Dictionary<Guid, ClashTest>();
            try
            {
                // Only removing a duplicate of the name can take the surviving set's links with it.
                if (matches.Count > 1)
                {
                    CopyTestsWithSources(document, tests);
                }

                foreach (int index in doomed)
                {
                    SavedItem copy = sets.Value[index].CreateCopy();
                    try
                    {
                        int count = sets.Value.Count;
                        sets.RemoveAt(index);
                        if (sets.Value.Count != count - 1)
                        {
                            throw new InvalidOperationException($"Не удалось удалить повторный набор «{set.DisplayName}».");
                        }
                    }
                    catch
                    {
                        copy.Dispose();
                        throw;
                    }

                    removed.Push((index, copy));
                }

                if (matches.Count == 0)
                {
                    sets.AddCopy(set);
                }
                else
                {
                    // Removals below the first match shift it.
                    ReplaceAt(sets, matches[0] - doomed.Count(index => index < matches[0]), set);
                }

                RestoreTestSources(document, tests);
                if (doomed.Count > 0)
                {
                    LogManager.Info(nameof(SelectionSetWriter),
                        $"Replaced set: name='{set.DisplayName}', removed={doomed.Count}, elapsedMs={timer.ElapsedMilliseconds}.");
                }
            }
            catch
            {
                foreach (var item in removed)
                {
                    sets.InsertCopy(item.Index, item.Copy);
                }

                throw;
            }
            finally
            {
                foreach (var item in removed)
                {
                    item.Copy.Dispose();
                }

                foreach (ClashTest copy in tests.Values)
                {
                    copy.Dispose();
                }
            }
        }


        // Tests point at a set by its ID, so a replaced set keeps the ID. A folder of older versions has no links.
        private static void ReplaceAt(DocumentSelectionSets sets, int index, SavedItem set)
        {
            if (!(sets.Value[index] is SelectionSet))
            {
                sets.ReplaceWithCopy(index, set);
                return;
            }

            Guid id = sets.Value[index].Guid;
            set.Guid = id;
            sets.ReplaceWithCopy(index, set);
            if (sets.Value[index].Guid != id)
            {
                throw new InvalidOperationException($"Не удалось сохранить связь с набором «{set.DisplayName}».");
            }
        }


        // Keep only test settings, without copying the potentially large tree of clash results.
        private static void CopyTestsWithSources(Document document, Dictionary<Guid, ClashTest> copies)
        {
            DocumentClashTests clashData = document.GetClash()?.TestsData;
            if (clashData == null)
            {
                return;
            }

            foreach (ClashTest test in clashData.RootTests().OfType<ClashTest>())
            {
                if (test.SelectionA.Selection.HasSelectionSources || test.SelectionB.Selection.HasSelectionSources)
                {
                    copies.Add(test.Guid, (ClashTest)test.CreateCopyWithoutChildren());
                }
            }
        }


        // Gives a test its links back where removing the duplicates cleared them.
        private static void RestoreTestSources(Document document, Dictionary<Guid, ClashTest> copies)
        {
            if (copies.Count == 0)
            {
                return;
            }

            DocumentClashTests clashData = document.GetClash().TestsData;
            foreach (var entry in copies)
            {
                using (ClashTest current = ClashDetectHelpers.ResolveClashTest(clashData, entry.Key))
                {
                    if (current == null)
                    {
                        throw new InvalidOperationException($"Не удалось найти проверку «{entry.Value.DisplayName}».");
                    }

                    if (SourceCount(current.SelectionA) < SourceCount(entry.Value.SelectionA)
                        || SourceCount(current.SelectionB) < SourceCount(entry.Value.SelectionB))
                    {
                        clashData.TestsEditTestFromCopy(current, entry.Value);
                    }
                }
            }
        }


        // Explicit selections do not have a source collection.
        private static int SourceCount(ClashSelection side)
        {
            return side.Selection.HasSelectionSources ? side.Selection.SelectionSources.Count : 0;
        }
    }
}
