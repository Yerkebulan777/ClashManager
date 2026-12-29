using ClashManager.Helpers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ClashManager.Tests
{
    public sealed class XmlHelperTests : IDisposable
    {
        public sealed class SampleRow
        {
            public string Name { get; set; }
            public int Count { get; set; }
        }


        private readonly string directory = CreateTempDirectory();


        public void Dispose()
        {
            try
            {
                Directory.Delete(directory, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }


        [Fact]
        public void SaveThenDeserialize_RoundTripsTheList()
        {
            string filePath = Path.Combine(directory, "conditions.xml");
            List<SampleRow> saved = new List<SampleRow>
            {
                new SampleRow { Name = "First", Count = 1 },
                new SampleRow { Name = " Second with spaces ", Count = -2 }
            };

            XmlHelper.SaveToFile(saved, filePath);
            List<SampleRow> loaded = XmlHelper.DeserializeFromFile<SampleRow>(filePath);

            Assert.NotEmpty(loaded);
            Assert.Equal(saved.Select(row => (row.Name, row.Count)), loaded.Select(row => (row.Name, row.Count)));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }


        [Fact]
        public void Save_OverAnExistingFile_ReplacesItsContent()
        {
            string filePath = Path.Combine(directory, "conditions.xml");
            XmlHelper.SaveToFile(new List<SampleRow> { new SampleRow { Name = "Old", Count = 1 } }, filePath);

            XmlHelper.SaveToFile(new List<SampleRow> { new SampleRow { Name = "New", Count = 2 } }, filePath);

            List<SampleRow> loaded = XmlHelper.DeserializeFromFile<SampleRow>(filePath);
            Assert.Single(loaded);
            Assert.Equal("New", loaded[0].Name);
            Assert.Equal(2, loaded[0].Count);
            Assert.Single(Directory.GetFiles(directory));
        }


        [Fact]
        public void Save_CreatesMissingDirectories()
        {
            string filePath = Path.Combine(directory, "Nested", "Deeper", "conditions.xml");

            XmlHelper.SaveToFile(new List<SampleRow> { new SampleRow { Name = "Row", Count = 0 } }, filePath);

            Assert.True(File.Exists(filePath));
        }


        [Fact]
        public void Deserialize_MissingFile_ReturnsEmptyList()
        {
            List<SampleRow> loaded = XmlHelper.DeserializeFromFile<SampleRow>(Path.Combine(directory, "missing.xml"));

            Assert.NotNull(loaded);
            Assert.Empty(loaded);
        }


        [Fact]
        public void Deserialize_CorruptFile_ThrowsInsteadOfSwallowingTheError()
        {
            string filePath = Path.Combine(directory, "corrupt.xml");
            File.WriteAllText(filePath, "<List><SampleRow><Name>broken</List>");

            Assert.ThrowsAny<Exception>(() => XmlHelper.DeserializeFromFile<SampleRow>(filePath));
        }


        [Fact]
        public void Save_WhenTheTargetCannotBeWritten_ThrowsAndRemovesTheTemporaryFile()
        {
            // A directory cannot be replaced by a file, so the final move fails.
            Assert.ThrowsAny<Exception>(() => XmlHelper.SaveToFile(new List<SampleRow>(), directory));

            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }


        private static string CreateTempDirectory()
        {
            string path = Path.Combine(Path.GetTempPath(), "ClashManager.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }
    }


    public sealed class PathHelperTests
    {
        // The system drive always exists, so GetFullPath normalizes it the same way on every machine.
        private static readonly char SystemDrive = Path.GetFullPath(Environment.SystemDirectory)[0];


        [Fact]
        public void MappedDrive_IsRewrittenToTheRemotePath()
        {
            string input = SystemDrive + @":\Models\Building\A.nwc";

            string result = PathHelper.GetUNCPath(input, drive => @"\\server\projects");

            Assert.Equal(@"\\server\projects\Models\Building\A.nwc", result);
        }


        [Fact]
        public void DriveRoot_IsRewrittenToTheShareRoot()
        {
            string input = SystemDrive + ":" + Path.DirectorySeparatorChar;

            string result = PathHelper.GetUNCPath(input, drive => @"\\server\projects");

            Assert.Equal(@"\\server\projects" + Path.DirectorySeparatorChar, result);
        }


        [Fact]
        public void UnmappedDrive_ReturnsTheFullPathUnchanged()
        {
            string input = SystemDrive + @":\Models\A.nwc";

            string result = PathHelper.GetUNCPath(input, drive => null);

            Assert.Equal(Path.GetFullPath(input), result);
        }


        [Theory]
        [InlineData("")]
        [InlineData("relative\\share")]
        public void MappingThatWouldProduceARelativePath_IsIgnored(string remotePath)
        {
            string input = SystemDrive + @":\Models\A.nwc";

            string result = PathHelper.GetUNCPath(input, drive => remotePath);

            Assert.Equal(Path.GetFullPath(input), result);
        }


        [Fact]
        public void UncPath_IsNotLookedUp()
        {
            bool resolverCalled = false;

            string result = PathHelper.GetUNCPath(@"\\server\share\Models\A.nwc", drive =>
            {
                resolverCalled = true;
                return @"\\other\share";
            });

            Assert.False(resolverCalled);
            Assert.Equal(@"\\server\share\Models\A.nwc", result);
        }


        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void EmptyPath_IsReturnedAsIs(string inputPath)
        {
            Assert.Equal(inputPath, PathHelper.GetUNCPath(inputPath, drive => null));
        }


        [Fact]
        public void RelativePath_IsMadeAbsolute()
        {
            string relative = "Models" + Path.DirectorySeparatorChar + "A.nwc";

            string result = PathHelper.GetUNCPath(relative, drive => null);

            Assert.Equal(Path.GetFullPath(relative), result);
        }
    }


    public sealed class FileNameHelperTests
    {
        [Fact]
        public void SingleModel_KeepsItsWholeNameWithoutExtension()
        {
            List<string> names = new List<string> { "3240_01_03_S1_AR_01_M3.nwc" };

            Assert.Equal("3240_01_03_S1_AR_01_M3", FileNameHelper.GetCommonName(names));
        }


        [Fact]
        public void ModelsOfDifferentDisciplines_ShareThePartBeforeTheDiscipline()
        {
            List<string> names = new List<string> { "3240_01_03_S1_AR_01_M3.nwc", "3240_01_03_S1_KR_01_M3.nwc" };

            Assert.Equal("3240_01_03_S1", FileNameHelper.GetCommonName(names));
        }


        [Fact]
        public void NamesThatDivergeInsideASegment_AreCutBackToTheLastSeparator()
        {
            List<string> names = new List<string> { "3240_01_03_S1_AR_01_M3.nwc", "3240_01_03_S1_AR_01_M4.nwc" };

            Assert.Equal("3240_01_03_S1_AR_01", FileNameHelper.GetCommonName(names));
        }


        [Fact]
        public void NamesWithoutASeparatorInTheSharedPart_KeepTheSharedCharacters()
        {
            List<string> names = new List<string> { "ModelA.nwc", "ModelB.nwc" };

            Assert.Equal("Model", FileNameHelper.GetCommonName(names));
        }


        [Fact]
        public void ShorterNameThatStartsTheOthers_IsTheCommonName()
        {
            List<string> names = new List<string> { "3240_01_03_S1.nwc", "3240_01.nwc" };

            Assert.Equal("3240_01", FileNameHelper.GetCommonName(names));
        }


        [Fact]
        public void CommonName_IsTheSameWhateverTheOrder()
        {
            List<string> first = new List<string> { "3240_01.nwc", "3240_01_03_S1_AR.nwc", "3240_01_03_S1_KR.nwc" };
            List<string> second = new List<string> { "3240_01_03_S1_KR.nwc", "3240_01.nwc", "3240_01_03_S1_AR.nwc" };

            Assert.Equal("3240_01", FileNameHelper.GetCommonName(first));
            Assert.Equal(FileNameHelper.GetCommonName(first), FileNameHelper.GetCommonName(second));
        }


        [Fact]
        public void CommonName_CutsBackWhenTheSharedStartEndsInsideEitherModelSegment()
        {
            List<string> names = new List<string> { "3240_01_03_S1x_AR.nwc", "3240_01_03_S1_AR.nwc" };

            Assert.Equal("3240_01_03", FileNameHelper.GetCommonName(names));
            names.Reverse();
            Assert.Equal("3240_01_03", FileNameHelper.GetCommonName(names));
        }


        [Fact]
        public void ZeroSegment_IsDoubled()
        {
            List<string> names = new List<string> { "3240_0_AR_01_M3.nwc" };

            Assert.Equal("3240_00_AR_01_M3", FileNameHelper.GetCommonName(names));
        }


        [Fact]
        public void RepeatedUnderscores_AreCollapsed()
        {
            List<string> names = new List<string> { "A__B_X.nwc", "A__B_Y.nwc" };

            Assert.Equal("A_B", FileNameHelper.GetCommonName(names));
        }


        [Fact]
        public void NamesWithoutASharedStart_GiveAnEmptyName()
        {
            List<string> names = new List<string> { "AR_1.nwc", "KR_2.nwc" };

            Assert.Equal(string.Empty, FileNameHelper.GetCommonName(names));
        }


        [Fact]
        public void EmptyList_GivesAnEmptyName()
        {
            Assert.Equal(string.Empty, FileNameHelper.GetCommonName(new List<string>()));
        }


        [Theory]
        [InlineData("012А")]
        [InlineData("012Б")]
        [InlineData("ЖК-А_Б12")]
        [InlineData("_00_M3")]
        [InlineData("3240_00_M3 (1)")]
        public void GetAssemblyPrefix_PreservesStandaloneNames(string stem)
        {
            Assert.Equal(stem, FileNameHelper.GetAssemblyPrefix(stem));
        }


        [Theory]
        [InlineData("3240-01-AR.nwc", "3240-01-KR.nwc", "3240-01")]
        [InlineData("3240.01.AR.nwc", "3240.01.KR.nwc", "3240.01")]
        [InlineData("ЖК А АР.nwc", "ЖК А КР.nwc", "ЖК А")]
        [InlineData("ЖК-А.01.АР.nwc", "ЖК-А_01_КР.nwc", "ЖК-А_01")]
        [InlineData("3240–01–AR.nwc", "3240.01.KR.nwc", "3240_01")]
        [InlineData("3240 (01) AR.nwc", "3240[01]KR.nwc", "3240_01")]
        [InlineData("ЖК_А_АР.nwc", "ЖК_А_КР.nwc", "ЖК_А")]
        [InlineData("ABC_B_AR.nwc", "ABC_B_KR.nwc", "ABC_B")]
        [InlineData("3240_АР1_АР.nwc", "3240_АР1_КР.nwc", "3240_АР1")]
        [InlineData("ЖК_Б12_АР.nwc", "жк_б12_КР.nwc", "ЖК_Б12")]
        [InlineData("3240_01_AR.nwc", "3240_01_KR.nwc", "3240_01")]
        [InlineData("3240_01_03_AR.nwc", "3240_01_04_SS.nwc", "3240_01")]
        [InlineData("3240_01_AR_01.nwc", "3240_01_AR_02.nwc", "3240_01")]
        [InlineData("012А_01_AR.nwc", "012А_02_KR.nwc", "012А")]
        [InlineData("0032_AR.nwc", "0032_SS.nwc", "0032")]
        [InlineData("ЖК-А_Б12_AR.nwc", "ЖК-А_Б12_SS.nwc", "ЖК-А_Б12")]
        [InlineData("3307_SS.nwc", "3240_AR.nwc", "3240")]
        public void GetAssemblyPrefix_ReusesNameChosenForAssembly(string first, string second, string expected)
        {
            string fileName = FileNameHelper.GetAssemblyFileName(new List<string> { first, second });

            Assert.Equal(expected, FileNameHelper.GetAssemblyPrefix(Path.GetFileNameWithoutExtension(fileName)));
        }


        [Fact]
        public void GetAssemblyFileName_DifferentSectionsKeepOnlyProjectCode()
        {
            List<string> names = Enumerable.Range(1, 8)
                .Select(section => $"3240_01_03_S{section}_AR_01_M3.nwc")
                .ToList();
            names.Add("3240_02_03_P1_AR_01_M3.nwc");

            Assert.Equal("3240_00_M3.nwf", FileNameHelper.GetAssemblyFileName(names));
            Assert.Equal("3240_00_M3.nwf", FileNameHelper.GetAssemblyFileName(names.Take(1).ToList()));
        }


        [Theory]
        [InlineData("AR")]
        [InlineData("ар")]
        public void GetAssemblyFileName_MostFrequentCodeWinsOverArchitecture(string section)
        {
            List<string> names = new List<string>
            {
                "3307_01_03_S2_SS_01_M3.nwc",
                "3307_01_03_S3_SS_01_M3.nwc",
                $"3240_01_03_S1_{section}_01_M3.nwc",
                "5678_01_03_S2_AR_01_M3.nwc"
            };

            Assert.Equal("3307_00_M3.nwf", FileNameHelper.GetAssemblyFileName(names));
        }


        [Fact]
        public void AssemblyFileName_UsesTheFirstAvailableDisciplineWhenArIsAbsent()
        {
            List<string> paths = new List<string>
            {
                @"01_PROJECT\III_6-1_SS\05_NWC\3307_01_03_S2_SS_01_M3.nwc",
                @"01_PROJECT\II_2-1_KR\05_NWC\0042_01_03_S1_KR_01_M3.nwc",
                @"01_PROJECT\II_2-1_KR\05_NWC\3240_01_03_S2_KR_01_M3.nwc"
            };

            Assert.Equal("0042_00_M3.nwf", FileNameHelper.GetAssemblyFileName(paths));
        }
    }
}
