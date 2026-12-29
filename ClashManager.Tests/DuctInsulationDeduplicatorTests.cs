using ClashManager.Helpers;
using System;
using System.Collections.Generic;
using System.Globalization;
using Xunit;

namespace ClashManager.Tests
{
    public sealed class DuctInsulationDeduplicatorTests
    {
        private static ClashElementSnapshot MakeElement(
            string key,
            DuctLayerRole role,
            Bounds3D bounds,
            string sourceFile = "OV.nwc",
            string systemName = "П1",
            string systemAbbreviation = null)
        {
            return new ClashElementSnapshot
            {
                ElementKey = key,
                SourceFile = sourceFile,
                Role = role,
                SystemName = systemName,
                SystemAbbreviation = systemAbbreviation,
                Bounds = bounds
            };
        }

        private static ClashElementSnapshot MakeWall(string key = "AR.nwc|wall-1")
        {
            return new ClashElementSnapshot
            {
                ElementKey = key,
                SourceFile = "AR.nwc",
                Role = DuctLayerRole.None,
                Bounds = Bounds3D.FromMinMax(0, 0, 0, 5000, 300, 3000)
            };
        }

        private static ClashPairSnapshot MakePair(
            ClashElementSnapshot sideA,
            ClashElementSnapshot sideB,
            bool isResolved = false)
        {
            return new ClashPairSnapshot
            {
                SideA = sideA,
                SideB = sideB,
                IsResolved = isResolved
            };
        }

        [Theory]
        [InlineData("Материалы изоляции воздуховодов", nameof(DuctLayerRole.DuctInsulation))]
        [InlineData("Изоляция воздуховодов", nameof(DuctLayerRole.DuctInsulation))]
        [InlineData("Duct Insulations", nameof(DuctLayerRole.DuctInsulation))]
        [InlineData("Duct Insulation", nameof(DuctLayerRole.DuctInsulation))]
        [InlineData("OST_DuctInsulations", nameof(DuctLayerRole.DuctInsulation))]
        [InlineData("  duct insulations  ", nameof(DuctLayerRole.DuctInsulation))]
        [InlineData("Внутренняя изоляция воздуховодов", nameof(DuctLayerRole.DuctLining))]
        [InlineData("Материалы внутренней изоляции воздуховодов", nameof(DuctLayerRole.DuctLining))]
        [InlineData("Duct Linings", nameof(DuctLayerRole.DuctLining))]
        [InlineData("Duct Lining", nameof(DuctLayerRole.DuctLining))]
        [InlineData("OST_DuctLinings", nameof(DuctLayerRole.DuctLining))]
        [InlineData("Воздуховоды", nameof(DuctLayerRole.DuctHost))]
        [InlineData("Воздуховод", nameof(DuctLayerRole.DuctHost))]
        [InlineData("Соединительные детали воздуховодов", nameof(DuctLayerRole.DuctHost))]
        [InlineData("Гибкие воздуховоды", nameof(DuctLayerRole.DuctHost))]
        [InlineData("Арматура воздуховодов", nameof(DuctLayerRole.DuctHost))]
        [InlineData("Ducts", nameof(DuctLayerRole.DuctHost))]
        [InlineData("Duct", nameof(DuctLayerRole.DuctHost))]
        [InlineData("Duct Fittings", nameof(DuctLayerRole.DuctHost))]
        [InlineData("Duct Fitting", nameof(DuctLayerRole.DuctHost))]
        [InlineData("Flex Ducts", nameof(DuctLayerRole.DuctHost))]
        [InlineData("Flex Duct", nameof(DuctLayerRole.DuctHost))]
        [InlineData("Duct Accessories", nameof(DuctLayerRole.DuctHost))]
        [InlineData("Duct Accessory", nameof(DuctLayerRole.DuctHost))]
        [InlineData("OST_DuctCurves", nameof(DuctLayerRole.DuctHost))]
        [InlineData("OST_DuctFitting", nameof(DuctLayerRole.DuctHost))]
        [InlineData("OST_FlexDuctCurves", nameof(DuctLayerRole.DuctHost))]
        [InlineData("OST_DuctAccessory", nameof(DuctLayerRole.DuctHost))]
        [InlineData("Воздухораспределители", nameof(DuctLayerRole.None))]
        [InlineData("Air Terminals", nameof(DuctLayerRole.None))]
        [InlineData("Трубы", nameof(DuctLayerRole.None))]
        [InlineData("Стены", nameof(DuctLayerRole.None))]
        [InlineData("", nameof(DuctLayerRole.None))]
        [InlineData(null, nameof(DuctLayerRole.None))]
        public void ClassifyCategory_RecognizesAllExpectedRoles(string category, string expectedRole)
        {
            DuctLayerRole expected = (DuctLayerRole)Enum.Parse(typeof(DuctLayerRole), expectedRole);
            Assert.Equal(expected, DuctInsulationDeduplicator.ClassifyCategory(category));
        }


        [Fact]
        public void ClassifyCategory_FixedArityOverload_ReturnsFirstMatchingRole()
        {
            Assert.Equal(
                DuctLayerRole.DuctInsulation,
                DuctInsulationDeduplicator.ClassifyCategory(null, "Стены", "OST_DuctInsulations", "Ducts", "Ignored"));
            Assert.Equal(
                DuctLayerRole.DuctHost,
                DuctInsulationDeduplicator.ClassifyCategory("", "Unknown", null, "  ", "Ducts"));
            Assert.Equal(
                DuctLayerRole.None,
                DuctInsulationDeduplicator.ClassifyCategory(null, "", "Стены", "Трубы", "Air Terminals"));
        }

        [Fact]
        public void FindDuplicateIndices_RemovesInnerDuctOnSideAOrSideB_KeepsOuterInsulation()
        {
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot duct = MakeElement("OV.nwc|duct-1", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(100, 100, 100, 2100, 500, 400));
            ClashElementSnapshot ins = MakeElement("OV.nwc|ins-1", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(100, 50, 50, 2100, 550, 450));

            // Duct & Insulation on Side A
            HashSet<int> sideAResult = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(ins, wall),
                MakePair(duct, wall)
            });
            Assert.Equal(new[] { 1 }, sideAResult);

            // Duct & Insulation on Side B
            HashSet<int> sideBResult = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(wall, duct),
                MakePair(wall, ins)
            });
            Assert.Equal(new[] { 0 }, sideBResult);
        }

        [Fact]
        public void FindDuplicateIndices_HandlesFlushEndsAndSmallRoundingPastOuterEnds()
        {
            ClashElementSnapshot wall = MakeWall();
            // Flush ends (dx = 0) and small rounding past outer ends (5 mm at each end, dx = -10 mm within 15 mm tolerance)
            ClashElementSnapshot flushDuct = MakeElement("OV.nwc|duct-flush", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(100, 100, 100, 2100, 500, 400));
            ClashElementSnapshot roundedDuct = MakeElement("OV.nwc|duct-round", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(95, 100, 100, 2105, 500, 400));
            ClashElementSnapshot ins = MakeElement("OV.nwc|ins-1", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(100, 50, 50, 2100, 550, 450));

            HashSet<int> duplicates = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(flushDuct, wall),
                MakePair(roundedDuct, wall),
                MakePair(ins, wall)
            });

            Assert.Equal(new HashSet<int> { 0, 1 }, duplicates);
        }

        [Theory]
        [InlineData("Соединительные детали воздуховодов")]
        [InlineData("Гибкие воздуховоды")]
        [InlineData("Арматура воздуховодов")]
        public void FindDuplicateIndices_RemovesDuctFittingsFlexDuctsAndAccessoriesUnderInsulation(string category)
        {
            DuctLayerRole role = DuctInsulationDeduplicator.ClassifyCategory(category);
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot inner = MakeElement("OV.nwc|inner-1", role, Bounds3D.FromMinMax(100, 100, 100, 600, 400, 400));
            ClashElementSnapshot ins = MakeElement("OV.nwc|ins-1", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(90, 60, 60, 610, 440, 440));

            HashSet<int> duplicates = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(ins, wall),
                MakePair(inner, wall)
            });

            Assert.Equal(new[] { 1 }, duplicates);
        }

        [Fact]
        public void FindDuplicateIndices_HandlesLiningHostAndInsulationHierarchy()
        {
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot lining = MakeElement("OV.nwc|lin-1", DuctLayerRole.DuctLining, Bounds3D.FromMinMax(100, 120, 120, 2100, 480, 380));
            ClashElementSnapshot duct = MakeElement("OV.nwc|duct-1", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(100, 100, 100, 2100, 500, 400));
            ClashElementSnapshot ins = MakeElement("OV.nwc|ins-1", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(100, 60, 60, 2100, 540, 440));

            // Duct + Lining -> keep Duct, remove Lining
            HashSet<int> ductAndLining = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(lining, wall),
                MakePair(duct, wall)
            });
            Assert.Equal(new[] { 0 }, ductAndLining);

            // Duct + Insulation + Lining -> keep only Insulation
            HashSet<int> allThree = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(lining, wall),
                MakePair(duct, wall),
                MakePair(ins, wall)
            });
            Assert.Equal(new HashSet<int> { 0, 1 }, allThree);
        }

        [Fact]
        public void FindDuplicateIndices_KeepsUninsulatedAdjacentDuctAgainstSameWall()
        {
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot ins1 = MakeElement("OV.nwc|ins-1", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(100, 50, 50, 2100, 550, 450));
            ClashElementSnapshot duct1 = MakeElement("OV.nwc|duct-1", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(100, 100, 100, 2100, 500, 400));
            ClashElementSnapshot uninsulatedDuct2 = MakeElement("OV.nwc|duct-2", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(100, 800, 100, 2100, 1200, 400));

            HashSet<int> duplicates = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(ins1, wall),
                MakePair(duct1, wall),
                MakePair(uninsulatedDuct2, wall)
            });

            Assert.Equal(new[] { 1 }, duplicates);
        }

        [Fact]
        public void FindDuplicateIndices_DiagonalInsulatedDuctRemovesOwnDuct_ButKeepsSmallUnrelatedDuctInsideAabb()
        {
            ClashElementSnapshot wall = MakeWall();
            // 45-degree diagonal duct spanning 3000 mm in X and Y; insulation is 100 mm thicker on each side
            ClashElementSnapshot diagDuct = MakeElement("OV.nwc|diag-duct", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(0, 0, 100, 3000, 3000, 400));
            ClashElementSnapshot diagIns = MakeElement("OV.nwc|diag-ins", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(-50, -50, 50, 3050, 3050, 450));
            // Small unrelated uninsulated duct inside the large AABB (axis delta > 400 mm)
            ClashElementSnapshot smallUnrelatedDuct = MakeElement("OV.nwc|small-duct", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(1200, 1200, 150, 1800, 1600, 350));

            HashSet<int> duplicates = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(diagIns, wall),
                MakePair(diagDuct, wall),
                MakePair(smallUnrelatedDuct, wall)
            });

            Assert.Equal(new[] { 1 }, duplicates);
        }

        [Fact]
        public void FindDuplicateIndices_DifferentSourceFiles_DoesNotDeduplicate()
        {
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot duct = MakeElement("OV1.nwc|duct-1", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(100, 100, 100, 2100, 500, 400), sourceFile: "OV1.nwc");
            ClashElementSnapshot ins = MakeElement("OV2.nwc|ins-1", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(100, 50, 50, 2100, 550, 450), sourceFile: "OV2.nwc");

            HashSet<int> duplicates = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(ins, wall),
                MakePair(duct, wall)
            });

            Assert.Empty(duplicates);
        }

        [Fact]
        public void FindDuplicateIndices_ChecksSystemNameCompatibility()
        {
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot ductP1 = MakeElement("OV.nwc|duct-1", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(100, 100, 100, 2100, 500, 400), systemName: "П1");
            ClashElementSnapshot insV1 = MakeElement("OV.nwc|ins-v1", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(100, 50, 50, 2100, 550, 450), systemName: "В1");
            ClashElementSnapshot insNoSys = MakeElement("OV.nwc|ins-null", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(100, 50, 50, 2100, 550, 450), systemName: null);

            // Different non-empty system names -> kept
            Assert.Empty(DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(insV1, wall),
                MakePair(ductP1, wall)
            }));

            // Missing system name on insulation while duct has one -> still deduplicated
            Assert.Equal(new[] { 1 }, DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(insNoSys, wall),
                MakePair(ductP1, wall)
            }));
        }

        [Fact]
        public void FindDuplicateIndices_TwoInsulatedDuctsClashingEachOther_KeepsOnlyOuterInsulationPair()
        {
            ClashElementSnapshot duct1 = MakeElement("OV.nwc|duct-1", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(0, 100, 100, 2000, 500, 400), systemName: "П1");
            ClashElementSnapshot ins1 = MakeElement("OV.nwc|ins-1", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(0, 50, 50, 2000, 550, 450), systemName: "П1");
            ClashElementSnapshot duct2 = MakeElement("OV.nwc|duct-2", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(500, 0, 150, 900, 2000, 450), systemName: "В1");
            ClashElementSnapshot ins2 = MakeElement("OV.nwc|ins-2", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(450, 0, 100, 950, 2000, 500), systemName: "В1");

            HashSet<int> duplicates = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(ins1, ins2),
                MakePair(ins1, duct2),
                MakePair(duct1, ins2),
                MakePair(duct1, duct2)
            });

            Assert.Equal(new HashSet<int> { 1, 2, 3 }, duplicates);
        }

        [Fact]
        public void FindDuplicateIndices_RespectsResolvedStatusGuard()
        {
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot duct = MakeElement("OV.nwc|duct-1", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(100, 100, 100, 2100, 500, 400));
            ClashElementSnapshot ins = MakeElement("OV.nwc|ins-1", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(100, 50, 50, 2100, 550, 450));

            // Resolved outer does NOT suppress active inner
            HashSet<int> resolvedOuter = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(ins, wall, isResolved: true),
                MakePair(duct, wall, isResolved: false)
            });
            Assert.Empty(resolvedOuter);

            // Active outer DOES suppress active or resolved inner
            HashSet<int> activeOuter = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(ins, wall, isResolved: false),
                MakePair(duct, wall, isResolved: false),
                MakePair(duct, wall, isResolved: true)
            });
            Assert.Equal(new HashSet<int> { 1, 2 }, activeOuter);
        }

        [Fact]
        public void FindDuplicateIndices_EmptyOrUnknownBounds_AreIgnoredSafely()
        {
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot ductEmpty = MakeElement("OV.nwc|duct-1", DuctLayerRole.DuctHost, Bounds3D.Empty);
            ClashElementSnapshot insUnknown = MakeElement("OV.nwc|ins-1", DuctLayerRole.DuctInsulation, Bounds3D.Unknown);

            HashSet<int> duplicates = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(insUnknown, wall),
                MakePair(ductEmpty, wall)
            });

            Assert.Empty(duplicates);
        }

        [Fact]
        public void ClashStatusFormatter_IncludesRemovedDuplicatesWhenPositive()
        {
            ClashRebuildResult rebuild = new ClashRebuildResult
            {
                HasEnoughModels = true,
                ExecutedTestIds = new Guid[2],
                SkippedUpToDateCount = 1,
                RemovedDuplicateCount = 3,
                Elapsed = TimeSpan.FromSeconds(4.2)
            };

            string seconds = (4.2).ToString("F1", CultureInfo.CurrentCulture);
            Assert.Equal(
                $"Проверки обновлены за {seconds} с: выполнено 2, актуальных 1, удалено дублей изоляции: 3.",
                ClashStatusFormatter.ClashUpdateText(rebuild));

            string tooltip = ClashStatusFormatter.ClashUpdateToolTip(rebuild);
            Assert.Contains("Удалено дублей (воздуховод под изоляцией): 3", tooltip);

            ClashReportBatchExportResult export = new ClashReportBatchExportResult(
                "C:\\Out",
                new[] { "a.xlsx", "b.html" },
                Array.Empty<string>(),
                removedDuplicateCount: 5);

            Assert.Equal(
                "Отчёты сохранены (2, удалено дублей изоляции: 5) в 10:00:00: C:\\Out",
                ClashStatusFormatter.ExportSuccessText(export, "10:00:00"));

            ClashReportBatchExportResult partial = new ClashReportBatchExportResult(
                "C:\\Out",
                new[] { "a.xlsx" },
                new[] { "err" },
                removedDuplicateCount: 4);
            Assert.Equal(
                "Отчёты сохранены частично (файлов: 1, ошибок: 1, удалено дублей изоляции: 4) в 10:00:00: C:\\Out",
                ClashStatusFormatter.ExportPartialText(partial, "10:00:00"));

            ClashReportBatchExportResult partialZero = new ClashReportBatchExportResult(
                "C:\\Out",
                new[] { "a.xlsx" },
                new[] { "err" },
                removedDuplicateCount: 0);
            Assert.Equal(
                "Отчёты сохранены частично (файлов: 1, ошибок: 1) в 10:00:00: C:\\Out",
                ClashStatusFormatter.ExportPartialText(partialZero, "10:00:00"));
        }

        [Fact]
        public void ClassifyCategory_ParamsOverload_PicksFirstMatchingRole()
        {
            Assert.Equal(
                DuctLayerRole.DuctInsulation,
                DuctInsulationDeduplicator.ClassifyCategory(null, "Стены", "Duct Insulation", "Duct"));
            Assert.Equal(
                DuctLayerRole.None,
                DuctInsulationDeduplicator.ClassifyCategory(null, "", "Стены", "Трубы"));
            Assert.Equal(
                DuctLayerRole.None,
                DuctInsulationDeduplicator.ClassifyCategory((string[])null));
        }

        [Fact]
        public void FindDuplicateIndices_SeparatesSystemNameAndSystemAbbreviation()
        {
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot duct = MakeElement(
                "OV.nwc|duct-1",
                DuctLayerRole.DuctHost,
                Bounds3D.FromMinMax(100, 100, 100, 2100, 500, 400),
                systemName: "П1 1",
                systemAbbreviation: "П1");
            ClashElementSnapshot insMatchingAbbr = MakeElement(
                "OV.nwc|ins-1",
                DuctLayerRole.DuctInsulation,
                Bounds3D.FromMinMax(100, 50, 50, 2100, 550, 450),
                systemName: null,
                systemAbbreviation: "П1");
            ClashElementSnapshot insDifferentAbbr = MakeElement(
                "OV.nwc|ins-2",
                DuctLayerRole.DuctInsulation,
                Bounds3D.FromMinMax(100, 50, 50, 2100, 550, 450),
                systemName: null,
                systemAbbreviation: "В1");

            // Matching abbreviation when SystemName is missing on insulation -> deduplicated
            Assert.Equal(new[] { 1 }, DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(insMatchingAbbr, wall),
                MakePair(duct, wall)
            }));

            // Conflicting abbreviation -> NOT deduplicated
            Assert.Empty(DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(insDifferentAbbr, wall),
                MakePair(duct, wall)
            }));
        }

        [Fact]
        public void FindDuplicateIndices_AllowsPerEndToleranceAtBothEnds_AndRejectsExceedingTolerance()
        {
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot ins = MakeElement("OV.nwc|ins-1", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(100, 50, 50, 2100, 550, 450));
            // 10 mm past outer at BOTH MinX and MaxX (dx = -20 mm, each end <= 15 mm) -> deduplicated
            ClashElementSnapshot ductWithinBothEnds = MakeElement("OV.nwc|duct-ok", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(90, 100, 100, 2110, 500, 400));
            // 16 mm past one end -> rejected
            ClashElementSnapshot ductPastLimit = MakeElement("OV.nwc|duct-bad", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(84, 100, 100, 2100, 500, 400));

            HashSet<int> duplicates = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(ins, wall),
                MakePair(ductWithinBothEnds, wall),
                MakePair(ductPastLimit, wall)
            });

            Assert.Equal(new[] { 1 }, duplicates);
        }

        [Fact]
        public void FindDuplicateIndices_RejectsEqualBoundsAndNonGreaterVolume()
        {
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot duct = MakeElement("OV.nwc|duct-1", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(100, 100, 100, 1100, 1100, 1100));
            ClashElementSnapshot insEqual = MakeElement("OV.nwc|ins-eq", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(100, 100, 100, 1100, 1100, 1100));
            // Grows +1 mm in Y (passes containment & MinOuterGrowthMm) but shrinks -15 mm in X so outerVol < innerVol
            ClashElementSnapshot insSmallerVol = MakeElement("OV.nwc|ins-small", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(115, 99, 100, 1100, 1100, 1100));

            Assert.Empty(DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(insEqual, wall),
                MakePair(duct, wall)
            }));

            Assert.Empty(DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(insSmallerVol, wall),
                MakePair(duct, wall)
            }));
        }

        [Fact]
        public void FindDuplicateIndices_BothOuterAndInnerResolved_RemovesInnerResolved()
        {
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot duct = MakeElement("OV.nwc|duct-1", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(100, 100, 100, 2100, 500, 400));
            ClashElementSnapshot ins = MakeElement("OV.nwc|ins-1", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(100, 50, 50, 2100, 550, 450));

            HashSet<int> duplicates = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(ins, wall, isResolved: true),
                MakePair(duct, wall, isResolved: true)
            });

            Assert.Equal(new[] { 1 }, duplicates);
        }

        [Fact]
        public void FindDuplicateIndices_NullOrDegenerateInputs_ReturnsEmptySafely()
        {
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot ductNoKey = MakeElement(string.Empty, DuctLayerRole.DuctHost, Bounds3D.FromMinMax(100, 100, 100, 2100, 500, 400));

            Assert.Empty(DuctInsulationDeduplicator.FindDuplicateIndices(null));
            Assert.Empty(DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(ductNoKey, wall)
            }));
            Assert.Empty(DuctInsulationDeduplicator.FindDuplicateIndices(new ClashPairSnapshot[]
            {
                null,
                MakePair(null, null),
                MakePair(MakeElement("OV.nwc|ins", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(0, 0, 0, 100, 100, 100)), MakeWall(string.Empty)),
                MakePair(ductNoKey, MakeWall(string.Empty))
            }));
        }

        [Fact]
        public void FindDuplicateIndices_FlatZeroVolumeBounds_UsesAxisGrowthFallback()
        {
            ClashElementSnapshot wall = MakeWall();
            ClashElementSnapshot flatDuct = MakeElement("OV.nwc|duct-flat", DuctLayerRole.DuctHost, Bounds3D.FromMinMax(100, 100, 500, 2100, 500, 500));
            ClashElementSnapshot flatIns = MakeElement("OV.nwc|ins-flat", DuctLayerRole.DuctInsulation, Bounds3D.FromMinMax(100, 50, 500, 2100, 550, 500));

            HashSet<int> duplicates = DuctInsulationDeduplicator.FindDuplicateIndices(new[]
            {
                MakePair(flatIns, wall),
                MakePair(flatDuct, wall)
            });

            Assert.Equal(new[] { 1 }, duplicates);
        }
    }
}
