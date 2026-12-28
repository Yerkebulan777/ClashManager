using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;

namespace ClashManager.Helpers
{
    internal static class ClashTestRoot
    {
        internal static SavedItemCollection RootTests(this DocumentClashTests data)
        {
#if NAVISWORKS2027
            return data.Value.TestsRoot.Children;
#else
            return data.Tests;
#endif
        }

        internal static void AddRootTestCopy(this DocumentClashTests data, ClashTest test)
        {
#if NAVISWORKS2027
            data.TestsAddCopy(data.Value.TestsRoot, test);
#else
            data.TestsAddCopy(test);
#endif
        }

        internal static void RemoveRootTestAt(this DocumentClashTests data, int index)
        {
#if NAVISWORKS2027
            data.TestsRemoveAt(data.Value.TestsRoot, index);
#else
            data.TestsRemoveAt(index);
#endif
        }

        internal static void ReplaceRootTestWithCopy(this DocumentClashTests data, int index, ClashTest test)
        {
#if NAVISWORKS2027
            data.TestsReplaceWithCopy(data.Value.TestsRoot, index, test);
#else
            data.TestsReplaceWithCopy(index, test);
#endif
        }
    }
}
