using DynamicData;
using Mutagen.Bethesda;
using Mutagen.Bethesda.FormKeys.SkyrimSE;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Analysis;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Utility;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Synthesis;
using Noggog;
using System.Collections.Concurrent;

namespace SRExteriorCitiesPatcher
{
    public class Program
    {
        // Cells and Worldspaces
        internal static Dictionary<Tuple<P2Int, FormKey>, IModContext<ISkyrimMod, ISkyrimModGetter, ICell, ICellGetter>> originalCellGrid = new();
        internal static Dictionary<P2Int, IModContext<ISkyrimMod, ISkyrimModGetter, ICell, ICellGetter>> tamrielCellGrids = new();
        internal static HashSet<P2Int> originalCells = new();

        internal static IModContext<ISkyrimMod, ISkyrimModGetter, ICell, ICellGetter>? tamrielPersistentCellContext;
        internal static IFormLinkGetter<ICellGetter> tamrielPersistentCell = new FormLink<ICellGetter>(FormKey.Factory("000D74:Skyrim.esm"));

        internal static Dictionary<FormKey, IModContext<ISkyrimMod, ISkyrimModGetter, ICell, ICellGetter>> worldspacesPersistentCellContexts = new();

        // SR Exterior Cities main plugin
        internal static ModKey srexMain;
        internal static bool srexModExists = false;
        internal static HashSet<FormKey> SREXMainFormIDs = new();

        // Doors
        internal static Dictionary<FormKey, IModContext<ISkyrimMod, ISkyrimModGetter, IPlacedObject, IPlacedObjectGetter>> srexDoors = new();

        // Counters
        internal static int nbTotal = 0;
        internal static int nbTempTotal = 0;
        internal static int nbPersistTotal = 0;

        // Worldspaces to move to Tamriel
        internal static List<FormKey> worldspacesToMove = new()
        {
            Skyrim.Worldspace.WhiterunWorld.FormKey,
            Skyrim.Worldspace.SolitudeWorld.FormKey,
            Skyrim.Worldspace.WindhelmWorld.FormKey,
            Skyrim.Worldspace.RiftenWorld.FormKey,
            Skyrim.Worldspace.MarkarthWorld.FormKey
        };

        private static readonly HashSet<ModKey> vanillaModKeys = new()
        {
            ModKey.FromNameAndExtension("Skyrim.esm"),
            ModKey.FromNameAndExtension("Update.esm"),
            ModKey.FromNameAndExtension("Dawnguard.esm"),
            ModKey.FromNameAndExtension("HearthFires.esm"),
            ModKey.FromNameAndExtension("Dragonborn.esm")
        };

        private static readonly List<FormKey> doorsToExclude = new()
        {
            FormKey.Factory("042283:Skyrim.esm"), // Rften main gate
            FormKey.Factory("042285:Skyrim.esm"), // Rften main gate min use
            FormKey.Factory("0F795E:Skyrim.esm"), // Rften canal gate 1
            FormKey.Factory("0E8289:Skyrim.esm"), // Rften canal gate 2
            FormKey.Factory("055FCA:Skyrim.esm"), // Windhelm main gate
            FormKey.Factory("0A17D3:Skyrim.esm"), // Windhelm main gate 2
            FormKey.Factory("101D9D:Skyrim.esm"), // Solitude main gate
            FormKey.Factory("037F1B:Skyrim.esm"), // Solitude main gate 2
            FormKey.Factory("01C38B:Skyrim.esm"), // Markarth main gate
            FormKey.Factory("0383C9:Skyrim.esm"), // Whiterun main gateway
            FormKey.Factory("01B1F3:Skyrim.esm"), // Whiterun main gate
        };


        private static readonly List<FormKey> persistentWorldspaceCells = new()
        {
            FormKey.Factory("016BE0:Skyrim.esm"), // Riften
            FormKey.Factory("01691F:Skyrim.esm"), // Windhelm
            FormKey.Factory("037EE6:Skyrim.esm"), // Solitude
            FormKey.Factory("01A270:Skyrim.esm"), // Whiterun
            FormKey.Factory("016E02:Skyrim.esm"), // Markarth
        };
        // City worldspace -> location used to replace GetInWorldspace conditions
        private static readonly Dictionary<FormKey, IFormLinkGetter<ILocationGetter>> cityWorldspaceLocations = new()
        {
            { Skyrim.Worldspace.WhiterunWorld.FormKey, Skyrim.Location.WhiterunLocation },
            { Skyrim.Worldspace.SolitudeWorld.FormKey, Skyrim.Location.SolitudeLocation },
            { Skyrim.Worldspace.WindhelmWorld.FormKey, Skyrim.Location.WindhelmLocation },
            { Skyrim.Worldspace.RiftenWorld.FormKey, Skyrim.Location.RiftenLocation },
            { Skyrim.Worldspace.MarkarthWorld.FormKey, Skyrim.Location.MarkarthLocation },
        };

        // "Partial Form" record flag (CELL/WRLD): subrecords absent from the override are inherited, not cleared
        private const int PartialFormFlag = 0x4000;


        /**
         * Returns the city location replacing a GetInWorldspace condition on a city worldspace, if any
         */
        private static IFormLinkGetter<ILocationGetter>? GetCityLocationForCondition(IConditionGetter condition)
        {
            if (condition.Data is not IGetInWorldspaceConditionDataGetter data) return null;
            if (!data.WorldspaceOrList.UsesLink()) return null;

            return cityWorldspaceLocations.TryGetValue(data.WorldspaceOrList.Link.FormKey, out var location) ? location : null;
        }


        /**
         * Swaps GetInWorldspace(<city worldspace>) conditions for GetInCurrentLoc(<city location>) in place.
         * Returns the number of conditions replaced. A null label keeps it quiet in debug mode.
         */
        private static int ReplaceWorldspaceConditions(IList<Condition> conditions, string? recordLabel)
        {
            int nbReplaced = 0;

            foreach (var condition in conditions)
            {
                var location = GetCityLocationForCondition(condition);
                if (location is null || condition.Data is not IGetInWorldspaceConditionDataGetter oldData) continue;

                // Keep the comparison, flags and run on settings, only swap the function and its parameter
                var newData = new GetInCurrentLocConditionData()
                {
                    RunOnType = oldData.RunOnType,
                    RunOnTypeIndex = oldData.RunOnTypeIndex,
                    FirstUnusedStringParameter = oldData.FirstUnusedStringParameter,
                    SecondUnusedIntParameter = oldData.SecondUnusedIntParameter,
                    SecondUnusedStringParameter = oldData.SecondUnusedStringParameter,
                };
                newData.Reference.SetTo(oldData.Reference);
                newData.Location.Link.SetTo(location.FormKey);

                condition.Data = newData;
                nbReplaced++;

                if (Settings.debug && recordLabel is not null)
                    System.Console.WriteLine("     " + recordLabel + ": GetInWorldspace " + oldData.WorldspaceOrList.Link.FormKey + " -> GetInCurrentLoc " + location.FormKey);
            }

            return nbReplaced;
        }

        private static bool HasCityWorldspaceCondition(IReadOnlyList<IConditionGetter> conditions) =>
            conditions.Any(c => GetCityLocationForCondition(c) is not null);

        // Compares conditions ignoring their unused parameters, which often hold leftover junk from the editors
        private static bool ConditionsEqual(IReadOnlyList<IConditionGetter> a, IReadOnlyList<IConditionGetter> b)
        {
            if (a.Count != b.Count) return false;

            static Condition Normalized(IConditionGetter condition)
            {
                var copy = condition.DeepCopy();

                // Each condition function's data type declares its own unused parameters
                var dataType = copy.Data.GetType();
                dataType.GetProperty("FirstUnusedStringParameter")?.SetValue(copy.Data, null);
                dataType.GetProperty("SecondUnusedStringParameter")?.SetValue(copy.Data, null);
                foreach (var name in new[] { "FirstUnusedIntParameter", "SecondUnusedIntParameter" })
                {
                    var unusedInt = dataType.GetProperty(name);
                    if (unusedInt is not null && unusedInt.PropertyType == typeof(int))
                        unusedInt.SetValue(copy.Data, 0);
                }
                return copy;
            }

            return a.Zip(b).All(pair => Normalized(pair.First).Equals(Normalized(pair.Second)));
        }

        private static HashSet<ModKey> GetMasters(IPatcherState<ISkyrimMod, ISkyrimModGetter> state, ModKey modKey)
        {
            if (!state.LoadOrder.TryGetValue(modKey, out var listing) || listing.Mod is null) return new();
            return listing.Mod.ModHeader.MasterReferences.Select(m => m.Master).ToHashSet();
        }


        /**
         * One plugin's copy of a record, for RebuildOverSrex. Record is null when Mutagen can't parse that copy.
         */
        private record RecordCopy<TMajor, TGetter>(ModKey ModKey, TGetter? Record, Func<TMajor> AddOverride)
            where TGetter : class;


        /**
         * SREX (or a SREX patch) wins a record it only touched to swap city worldspace conditions, but it carries
         * an older copy that drops a mod's edits (a mod it doesn't have as master). Rebuild the record from the
         * mod's version and redo the swap. Only done when the SREX change is exactly that swap, else it's reported.
         * copies: every plugin's copy, winner first. Returns the number of conditions replaced, or -1 when nothing was done.
         */
        private static int RebuildOverSrex<TMajor, TGetter>(IPatcherState<ISkyrimMod, ISkyrimModGetter> state,
                                                            IReadOnlyList<RecordCopy<TMajor, TGetter>> copies,
                                                            Func<TGetter, IReadOnlyList<IConditionGetter>> getConditions,
                                                            Func<TMajor, IList<Condition>> conditionsOf,
                                                            string label)
            where TMajor : class, TGetter
            where TGetter : class
        {
            if (copies.Count < 2) return -1;

            var winner = copies[0];
            if (!IsSrexPlugin(winner.ModKey)) return -1;

            // The mod edit SREX's copy may be dropping
            var modCopy = copies.FirstOrDefault(c => !IsSrexPlugin(c.ModKey));
            if (modCopy is null || modCopy.Record is null || vanillaModKeys.Contains(modCopy.ModKey)) return -1;
            if (!HasCityWorldspaceCondition(getConditions(modCopy.Record))) return -1;

            // A SREX plugin mastering the mod already carries its edits
            var masters = GetMasters(state, winner.ModKey);
            if (masters.Contains(modCopy.ModKey)) return -1;

            // The version the SREX plugin was made from
            var baseCopy = copies.Skip(1).FirstOrDefault(c => masters.Contains(c.ModKey));
            if (baseCopy is null || baseCopy.Record is null) return -1;

            if (winner.Record is null)
            {
                // Can't compare, but SREX only overrides dialogue and packages for this swap
                System.Console.WriteLine("     " + label + ": can't read " + winner.ModKey + "'s copy, assuming it only swaps the worldspace conditions");
            }
            else
            {
                var expected = getConditions(baseCopy.Record).Select(c => c.DeepCopy()).ToList();
                ReplaceWorldspaceConditions(expected, null);
                if (!ConditionsEqual(expected, getConditions(winner.Record)))
                {
                    System.Console.WriteLine("     " + label + ": " + winner.ModKey + " changes more than the worldspace conditions, so " +
                        modCopy.ModKey + "'s edits stay overwritten. Load " + modCopy.ModKey + " after it or patch this record by hand.");
                    return -1;
                }
            }

            var record = modCopy.AddOverride();
            int nbReplaced = ReplaceWorldspaceConditions(conditionsOf(record), label);

            System.Console.WriteLine("     " + label + ": rebuilt from " + modCopy.ModKey + " over " + winner.ModKey);

            return nbReplaced;
        }


        /**
         * Every plugin's copy of a package, winner first, read one by one so an unparseable copy doesn't hide the others
         */
        private static List<RecordCopy<IPackage, IPackageGetter>> GetPackageCopies(IPatcherState<ISkyrimMod, ISkyrimModGetter> state, FormKey formKey)
        {
            List<RecordCopy<IPackage, IPackageGetter>> copies = new();
            foreach (var listing in state.LoadOrder.PriorityOrder)
            {
                if (listing.Mod is null || !listing.Mod.Packages.ContainsKey(formKey)) continue;

                IPackageGetter? record = null;
                try
                {
                    record = listing.Mod.Packages[formKey];
                    _ = record.Conditions.Count;
                }
                catch (Exception)
                {
                    record = null;
                }

                var captured = record;
                copies.Add(new(listing.ModKey, record, () => state.PatchMod.Packages.GetOrAddAsOverride(captured!)));
            }
            return copies;
        }


        /**
         * Replaces GetInWorldspace(<city worldspace>) conditions on dialogue responses and AI packages with
         * GetInCurrentLoc(<city location>), as the city worldspaces are no longer used once their content lives in Tamriel
         */
        internal static void FixWorldspaceConditions(IPatcherState<ISkyrimMod, ISkyrimModGetter> state, ILinkCache cache)
        {
            int nbConditions = 0;
            int nbInfos = 0;
            int nbRebuilt = 0;

            foreach (var infoContext in state.LoadOrder.PriorityOrder.DialogResponses().WinningContextOverrides(cache))
            {
                if (!HasCityWorldspaceCondition(infoContext.Record.Conditions)) continue;

                var info = infoContext.GetOrAddAsOverride(state.PatchMod);
                nbInfos++;
                nbConditions += ReplaceWorldspaceConditions(info.Conditions, "INFO " + info.FormKey);
            }

            // Records SREX or its patches win while carrying an older copy
            var srexMods = state.LoadOrder.PriorityOrder
                .Where(l => l.Mod is not null && IsSrexPlugin(l.ModKey))
                .Select(l => l.Mod!)
                .ToList();

            HashSet<FormKey> srexInfoKeys = new();
            foreach (var mod in srexMods)
                srexInfoKeys.UnionWith(mod.EnumerateMajorRecords<IDialogResponsesGetter>().Select(r => r.FormKey));

            foreach (var formKey in srexInfoKeys)
            {
                var copies = state.LinkCache.ResolveAllContexts<IDialogResponses, IDialogResponsesGetter>(formKey)
                    .Select(c => new RecordCopy<IDialogResponses, IDialogResponsesGetter>(c.ModKey, c.Record, () => c.GetOrAddAsOverride(state.PatchMod)))
                    .ToList();
                int replaced = RebuildOverSrex(state, copies, r => r.Conditions, r => r.Conditions, "INFO " + formKey);
                if (replaced < 0) continue;

                nbInfos++;
                nbRebuilt++;
                nbConditions += replaced;
            }

            System.Console.WriteLine("Replaced " + nbConditions + " GetInWorldspace conditions in " + nbInfos + " dialogue responses (" + nbRebuilt + " rebuilt over SREX)");

            nbConditions = 0;
            nbRebuilt = 0;
            int nbPackages = 0;

            // Some plugins ship packages Mutagen can't parse (e.g. a PKCU count mismatch), which would abort a
            // whole-load-order enumeration, so collect the FormKeys from the record headers and read each one on its own
            HashSet<FormKey> packageKeys = new();
            foreach (var listing in state.LoadOrder.PriorityOrder)
            {
                if (listing.Mod is null) continue;
                packageKeys.UnionWith(listing.Mod.Packages.FormKeys);
            }

            foreach (var formKey in packageKeys)
            {
                IModContext<ISkyrimMod, ISkyrimModGetter, IPackage, IPackageGetter>? packageContext = null;
                try
                {
                    state.LinkCache.TryResolveContext<IPackage, IPackageGetter>(formKey, out packageContext);
                }
                catch (Exception)
                {
                    packageContext = null;
                }

                // SREX winning, or a winner Mutagen can't read: look at each plugin's copy
                if (packageContext is null || IsSrexPlugin(packageContext.ModKey))
                {
                    var copies = GetPackageCopies(state, formKey);
                    if (copies.Count == 0) continue;

                    if (!IsSrexPlugin(copies[0].ModKey))
                    {
                        if (copies[0].Record is null)
                            System.Console.WriteLine("     Skipped unreadable package " + formKey + " in " + copies[0].ModKey);
                        continue;
                    }

                    var name = copies.Select(c => c.Record?.EditorID).FirstOrDefault(e => e is not null);
                    int replaced = RebuildOverSrex(state, copies, r => r.Conditions, r => r.Conditions, "PACK " + formKey + " (" + name + ")");
                    if (replaced < 0) continue;

                    nbPackages++;
                    nbRebuilt++;
                    nbConditions += replaced;
                    continue;
                }

                try
                {
                    if (!HasCityWorldspaceCondition(packageContext.Record.Conditions)) continue;

                    var package = packageContext.GetOrAddAsOverride(state.PatchMod);
                    nbPackages++;
                    nbConditions += ReplaceWorldspaceConditions(package.Conditions, "PACK " + package.FormKey + " (" + package.EditorID + ")");
                }
                catch (Exception ex)
                {
                    System.Console.WriteLine("     Skipped unreadable package " + formKey + " in " + packageContext.ModKey + ": " + ex.Message);
                }
            }

            System.Console.WriteLine("Replaced " + nbConditions + " GetInWorldspace conditions in " + nbPackages + " packages (" + nbRebuilt + " rebuilt over SREX)");

            // Every other record type that carries conditions, wherever they sit in the record
            int nbOther = 0;
            nbConditions = 0;
            void Count((int records, int conditions) result) { nbOther += result.records; nbConditions += result.conditions; }

            Count(FixConditionsOfType<IQuest, IQuestGetter>(state, "QUST"));
            Count(FixConditionsOfType<IScene, ISceneGetter>(state, "SCEN"));
            Count(FixConditionsOfType<IMusicTrack, IMusicTrackGetter>(state, "MUST"));
            Count(FixConditionsOfType<IPerk, IPerkGetter>(state, "PERK"));
            Count(FixConditionsOfType<IMagicEffect, IMagicEffectGetter>(state, "MGEF"));
            Count(FixConditionsOfType<ISpell, ISpellGetter>(state, "SPEL"));
            Count(FixConditionsOfType<IObjectEffect, IObjectEffectGetter>(state, "ENCH"));
            Count(FixConditionsOfType<IIngestible, IIngestibleGetter>(state, "ALCH"));
            Count(FixConditionsOfType<IScroll, IScrollGetter>(state, "SCRL"));
            Count(FixConditionsOfType<IIdleAnimation, IIdleAnimationGetter>(state, "IDLE"));
            Count(FixConditionsOfType<ILoadScreen, ILoadScreenGetter>(state, "LSCR"));
            Count(FixConditionsOfType<IConstructibleObject, IConstructibleObjectGetter>(state, "COBJ"));
            Count(FixConditionsOfType<IStoryManagerQuestNode, IStoryManagerQuestNodeGetter>(state, "SMQN"));
            Count(FixConditionsOfType<IStoryManagerBranchNode, IStoryManagerBranchNodeGetter>(state, "SMBN"));
            Count(FixConditionsOfType<IStoryManagerEventNode, IStoryManagerEventNodeGetter>(state, "SMEN"));
            Count(FixConditionsOfType<IFaction, IFactionGetter>(state, "FACT"));
            Count(FixConditionsOfType<ICameraPath, ICameraPathGetter>(state, "CPTH"));

            System.Console.WriteLine("Replaced " + nbConditions + " GetInWorldspace conditions in " + nbOther + " other records (quests, scenes, music...)");
        }


        /**
         * Finds the winning records of one type that link a city worldspace, and swaps the city worldspace
         * conditions found anywhere inside them. Records SREX or its patches win are left to them.
         * Returns (records patched, conditions replaced).
         */
        private static (int records, int conditions) FixConditionsOfType<TMajor, TGetter>(IPatcherState<ISkyrimMod, ISkyrimModGetter> state, string typeLabel)
            where TMajor : class, ISkyrimMajorRecord, TGetter
            where TGetter : class, ISkyrimMajorRecordGetter
        {
            int nbRecords = 0;
            int nbConditions = 0;

            // Read FormKeys from the record headers, then each record on its own, so one unparseable record doesn't stop the rest
            HashSet<FormKey> formKeys = new();
            foreach (var listing in state.LoadOrder.PriorityOrder)
            {
                if (listing.Mod is null) continue;
                formKeys.UnionWith(listing.Mod.GetTopLevelGroup<TGetter>().FormKeys);
            }

            foreach (var formKey in formKeys)
            {
                string label = typeLabel + " " + formKey;
                try
                {
                    if (!state.LinkCache.TryResolveContext<TMajor, TGetter>(formKey, out var context)) continue;
                    if (IsSrexPlugin(context.ModKey)) continue;
                    if (!context.Record.EnumerateFormLinks().Any(l => cityWorldspaceLocations.ContainsKey(l.FormKey))) continue;

                    // The link may be a script property or a list entry rather than a condition: check on a scratch copy first
                    if (ReplaceConditionsDeep(context.Record.DeepCopy(), null) == 0) continue;

                    var record = context.GetOrAddAsOverride(state.PatchMod);
                    label += " (" + record.EditorID + ")";
                    nbConditions += ReplaceConditionsDeep(record, label);
                    nbRecords++;
                }
                catch (Exception ex)
                {
                    System.Console.WriteLine("     Skipped unreadable " + label + ": " + ex.Message);
                }
            }

            return (nbRecords, nbConditions);
        }


        /**
         * Walks a record (its Skyrim sub-objects and lists) and swaps city worldspace conditions in every condition list found
         */
        private static int ReplaceConditionsDeep(object? obj, string? label) =>
            ReplaceConditionsDeep(obj, label, new HashSet<object>(ReferenceEqualityComparer.Instance));

        private static int ReplaceConditionsDeep(object? obj, string? label, HashSet<object> seen)
        {
            if (obj is null || obj is string) return 0;

            var type = obj.GetType();
            if (type.IsPrimitive || type.IsEnum || type.IsValueType) return 0;
            if (!seen.Add(obj)) return 0;

            if (obj is IList<Condition> conditions)
                return ReplaceWorldspaceConditions(conditions, label);

            if (obj is System.Collections.IEnumerable items)
            {
                // Only lists of Skyrim objects (skip byte buffers, strings lists...)
                var elementType = type.GetInterfaces()
                    .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                    ?.GetGenericArguments()[0];
                if (elementType is null || !IsSkyrimType(elementType)) return 0;

                int total = 0;
                foreach (var item in items)
                    total += ReplaceConditionsDeep(item, label, seen);
                return total;
            }

            if (!IsSkyrimType(type)) return 0;

            int nbReplaced = 0;
            foreach (var property in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (!property.CanRead || property.GetIndexParameters().Length > 0) continue;

                var propertyType = property.PropertyType;
                if (propertyType.IsValueType || propertyType == typeof(string)) continue;

                object? value;
                try { value = property.GetValue(obj); }
                catch (Exception) { continue; }

                nbReplaced += ReplaceConditionsDeep(value, label, seen);
            }
            return nbReplaced;
        }

        private static bool IsSkyrimType(Type type) =>
            type.Namespace == "Mutagen.Bethesda.Skyrim" && !typeof(IFormLinkGetter).IsAssignableFrom(type);


        /**
         * Forwards the location (XLCN) of Tamriel cells touched by SREX, its patches or this patch.
         * Picks the last override that intentionally changed the location (differs from the value its own masters had),
         * so a later plugin that merely carries an older copy of the cell doesn't revert it.
         */
        internal static void ForwardCellLocations(IPatcherState<ISkyrimMod, ISkyrimModGetter> state, ILinkCache cache)
        {
            var patchKey = state.PatchMod.ModKey;

            // Cells already in the patch
            Dictionary<FormKey, ICellGetter> patchCells = new();
            foreach (var cell in state.PatchMod.EnumerateMajorRecords<ICellGetter>())
                patchCells.TryAdd(cell.FormKey, cell);

            // Candidate cells: edited by SREX, an SREX patch or this patch
            HashSet<FormKey> candidates = new(patchCells.Keys);
            foreach (var listing in state.LoadOrder.ListedOrder)
            {
                if (listing.Mod is null || listing.ModKey == patchKey) continue;
                if (!listing.ModKey.Equals(srexMain) && !listing.ModKey.FileName.String.Contains("SREX AIO", StringComparison.Ordinal)) continue;

                foreach (var cell in listing.Mod.EnumerateMajorRecords<ICellGetter>())
                    candidates.Add(cell.FormKey);
            }

            Dictionary<ModKey, HashSet<ModKey>> mastersCache = new();
            HashSet<ModKey> GetMasters(ModKey modKey)
            {
                if (mastersCache.TryGetValue(modKey, out var masters)) return masters;
                masters = new();
                if (state.LoadOrder.TryGetValue(modKey, out var listing) && listing.Mod is not null)
                    masters.UnionWith(listing.Mod.ModHeader.MasterReferences.Select(m => m.Master));
                mastersCache[modKey] = masters;
                return masters;
            }

            // Location as stored by a cell record; null when a partial form omits it (= inherited, no change)
            static bool HasOwnLocation(ICellGetter cell) =>
                !cell.Location.IsNull || (cell.MajorRecordFlagsRaw & PartialFormFlag) == 0;

            int nbForwarded = 0;

            foreach (var tamrielCellContext in tamrielCellGrids.Values)
            {
                var formKey = tamrielCellContext.Record.FormKey;
                if (!candidates.Contains(formKey)) continue;

                // All overrides except this patch, in load order (origin first)
                var chain = cache.ResolveAllSimpleContexts<ICellGetter>(formKey)
                    .Where(c => c.ModKey != patchKey)
                    .Reverse()
                    .ToList();
                if (chain.Count < 2) continue;

                FormKey? intended = chain[0].Record.Location.FormKeyNullable; // last intentional location
                FormKey? effective = intended;                                 // location the engine would end up with

                for (int i = 1; i < chain.Count; i++)
                {
                    var record = chain[i].Record;
                    if (!HasOwnLocation(record)) continue;

                    var value = record.Location.FormKeyNullable;
                    effective = value;

                    // Value this plugin saw from its own masters (latest earlier override among them)
                    var masters = GetMasters(chain[i].ModKey);
                    FormKey? masterValue = null;
                    bool masterFound = false;
                    for (int j = i - 1; j >= 0 && !masterFound; j--)
                    {
                        if (!masters.Contains(chain[j].ModKey) || !HasOwnLocation(chain[j].Record)) continue;
                        masterValue = chain[j].Record.Location.FormKeyNullable;
                        masterFound = true;
                    }

                    if (!masterFound || value != masterValue)
                        intended = value;
                }

                // What the patch currently ends up with for that cell
                FormKey? current = effective;
                if (patchCells.TryGetValue(formKey, out var patchCell) && HasOwnLocation(patchCell))
                    current = patchCell.Location.FormKeyNullable;

                if (current == intended) continue;

                var cellState = tamrielCellContext.GetOrAddAsOverride(state.PatchMod);
                if (cellState is null) continue;

                if (intended is null)
                    cellState.Location.Clear();
                else
                    cellState.Location.SetTo(intended.Value);

                nbForwarded++;

                if (Settings.debug)
                    System.Console.WriteLine("     Cell " + formKey + " (" + cellState.EditorID + "): location " + current + " -> " + intended);
            }

            System.Console.WriteLine("Forwarded the location of " + nbForwarded + " cells");
        }


        /**
         * Moves placed objects/NPCs/hazards from the city worldspace to the corresponding Tamriel cell
         */
        internal static void DoSimpleMove(IPatcherState<ISkyrimMod, ISkyrimModGetter> state, IModContext<ISkyrimMod, ISkyrimModGetter, IPlaced, IPlacedGetter> placed)
        {
            // Get parent cell 
            placed.TryGetParentSimpleContext<ICellGetter>(out var cell);

            // Ignore null 
            if (cell is null || cell.Record is null) return;
            if (placed is null) return;

            // Get the parent worldspace
            placed.TryGetParentSimpleContext<IWorldspaceGetter>(out var parent);
            if (parent is null || parent.Record is null) return;

            // Object in worldspaces
            if (worldspacesToMove.Contains(parent.Record.FormKey))
            {
                if (Settings.debug)
                    System.Console.WriteLine("Object found in worldspace!");

                if (persistentWorldspaceCells.Contains(cell.Record.FormKey))
                {
                    if (!worldspacesPersistentCellContexts.TryGetValue(cell.Record.FormKey, out var originalCellContext)) return;

                    // Get the original 
                    var original = originalCellContext.GetOrAddAsOverride(state.PatchMod);
                    if (original is null) return;

                    // Open/copy the PlacedObject in the patch mod
                    var placedState = placed.GetOrAddAsOverride(state.PatchMod);

                    // Move persistent objects to the Tamriel Persistent cell
                    if (original.Persistent.Contains(placedState))
                    {
                        if (tamrielPersistentCellContext is null) return;

                        // Get the Tamriel Persistent cell
                        var tamPersistCell = tamrielPersistentCellContext.GetOrAddAsOverride(state.PatchMod);
                        if (tamPersistCell is null) return;


                        // Remove from the original worldspace cell and move to the Tamriel Persistent cell
                        original.Persistent.Remove(placedState);
                        tamPersistCell.Persistent.Add(placedState);

                        // Count
                        nbPersistTotal++;
                        nbTotal++;

                        if (Settings.debug)
                            System.Console.WriteLine("Persistent object moved from " + parent.Record.EditorID + " " + original.Grid?.Point.ToString() + " to " + tamPersistCell.FormKey);
                    }
                }
                else
                {
                    // Ignore if the cell grid is null
                    if (cell.Record.Grid is null) return;

                    // Get the relevant cells
                    if (!tamrielCellGrids.TryGetValue(cell.Record.Grid.Point, out var tamrielCellContext)) return;
                    if (!originalCellGrid.TryGetValue(new Tuple<P2Int, FormKey>(cell.Record.Grid.Point, cell.Record.FormKey), out var originalCellContext)) return;

                    // Ignore cell 0,0 objects
                    if (cell.Record.Grid.Point.IsZero) return;

                    // Get the original 
                    var original = originalCellContext.GetOrAddAsOverride(state.PatchMod);
                    if (original is null) return;

                    // Open/copy the PlacedObject in the patch mod
                    var placedState = placed.GetOrAddAsOverride(state.PatchMod);



                    // Move the temporary object to the Tamriel worldspace
                    if (original.Temporary.Contains(placedState))
                    {
                        var tamriel = tamrielCellContext.GetOrAddAsOverride(state.PatchMod);
                        if (tamriel is null) return;

                        // Remove from the original worldspace cell and move to the corresponding Tamriel cell
                        original.Temporary.Remove(placedState);
                        tamriel.Temporary.Add(placedState);

                        // Count
                        nbTempTotal++;
                        nbTotal++;

                        if (Settings.debug)
                            System.Console.WriteLine("Temporary object moved from " + parent.Record.EditorID + " " + original.Grid?.Point.ToString() + " to " + tamriel.Grid?.Point.ToString());
                    }
                }
            }

            // Show progress every 1000 records moved
            if (nbTotal % 1000 == 0 && nbTotal > 0)
                System.Console.WriteLine("Moved " + nbTotal + " objects...");
        }


        // Mod-added Tamriel objects, by base, that may be a mod's stand-in for one of its city objects
        internal static Dictionary<FormKey, List<IModContext<ISkyrimMod, ISkyrimModGetter, IPlacedObject, IPlacedObjectGetter>>> tamrielModObjectsByBase = new();

        private const int InitiallyDisabledFlag = 0x800;

        internal static void IndexTamrielModObject(IModContext<ISkyrimMod, ISkyrimModGetter, IPlacedObject, IPlacedObjectGetter> placed)
        {
            var record = placed.Record;

            // Vanilla Tamriel copies of city objects are SREX's own business
            if (vanillaModKeys.Contains(record.FormKey.ModKey)) return;
            if (record.IsDeleted || (record.MajorRecordFlagsRaw & InitiallyDisabledFlag) != 0) return;
            if (record.Placement is null) return;

            if (!placed.TryGetParentSimpleContext<IWorldspaceGetter>(out var worldspace) || worldspace.Record is null) return;
            if (!worldspace.Record.FormKey.Equals(Skyrim.Worldspace.Tamriel.FormKey)) return;

            if (!tamrielModObjectsByBase.TryGetValue(record.Base.FormKey, out var list))
            {
                list = new();
                tamrielModObjectsByBase[record.Base.FormKey] = list;
            }
            list.Add(placed);
        }

        internal static void MoveObject(IPatcherState<ISkyrimMod, ISkyrimModGetter> state,
                                        IModContext<ISkyrimMod, ISkyrimModGetter, IPlacedObject, IPlacedObjectGetter> placed,
                                        List<IModContext<ISkyrimMod, ISkyrimModGetter, IPlacedObject, IPlacedObjectGetter>> movedObjects)
        {
            int before = nbTotal;
            DoSimpleMove(state, placed);
            if (nbTotal > before) movedObjects.Add(placed);
        }

        private static bool IsSrexPlugin(ModKey modKey) =>
            modKey.Equals(srexMain) || modKey.FileName.String.Contains("SREX AIO", StringComparison.Ordinal);

        private static float Distance(P3Float a, P3Float b)
        {
            float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /**
         * Some mods (e.g. Missives) place a copy of their city objects in Tamriel, at the same spot.
         * Once SREX moves the city object into Tamriel both show up, so disable the mod's Tamriel copy.
         */
        internal static int DisableTamrielDuplicates(IPatcherState<ISkyrimMod, ISkyrimModGetter> state,
                                                     ILinkCache cache,
                                                     List<IModContext<ISkyrimMod, ISkyrimModGetter, IPlacedObject, IPlacedObjectGetter>> movedObjects)
        {
            HashSet<FormKey> disabled = new();

            foreach (var moved in movedObjects)
            {
                var record = moved.Record;
                if (record.Placement is null) continue;
                if (!tamrielModObjectsByBase.TryGetValue(record.Base.FormKey, out var candidates)) continue;

                // A SREX patch handling the city object already decided which copy stays
                var allContexts = cache.ResolveAllSimpleContexts<IPlacedObjectGetter>(record.FormKey).ToList();
                if (allContexts.Any(c => IsSrexPlugin(c.ModKey))) continue;

                // Compare against the current position and the one the defining mod gave it,
                // since a later patch may have moved the city object away from the mod's Tamriel copy
                List<P3Float> positions = new() { record.Placement.Position };
                var origin = allContexts.LastOrDefault();
                if (origin?.Record.Placement is not null)
                    positions.Add(origin.Record.Placement.Position);

                IModContext<ISkyrimMod, ISkyrimModGetter, IPlacedObject, IPlacedObjectGetter>? best = null;
                float bestDistance = float.MaxValue;
                foreach (var candidate in candidates)
                {
                    // Only the moved object's own mod placing a copy counts as a duplicate
                    if (!candidate.Record.FormKey.ModKey.Equals(record.FormKey.ModKey)) continue;
                    if (disabled.Contains(candidate.Record.FormKey)) continue;

                    // Leave it to SREX or its patches if they already handle it
                    var candidateContexts = cache.ResolveAllSimpleContexts<IPlacedObjectGetter>(candidate.Record.FormKey).ToList();
                    if (candidateContexts.Count == 0 || candidateContexts.Any(c => IsSrexPlugin(c.ModKey))) continue;
                    var winner = candidateContexts[0];
                    if (winner.Record.IsDeleted || (winner.Record.MajorRecordFlagsRaw & InitiallyDisabledFlag) != 0) continue;

                    float d = positions.Min(p => Distance(p, candidate.Record.Placement!.Position));
                    if (d <= Settings.duplicateDistance && d < bestDistance)
                    {
                        best = candidate;
                        bestDistance = d;
                    }
                }

                if (best is null) continue;

                var duplicate = best.GetOrAddAsOverride(state.PatchMod);
                duplicate.Disable(IPlaced.DisableType.SafeDisable);
                disabled.Add(best.Record.FormKey);

                System.Console.WriteLine("    Disabled Tamriel duplicate " + best.Record.FormKey + " of moved " + record.FormKey + " (" + bestDistance.ToString("0") + " units apart)");
            }

            return disabled.Count;
        }


        /**
         * Alters the door placement, flags and enableparent accordingly
         */
        internal static void DoDoorDisplacement(IPatcherState<ISkyrimMod, ISkyrimModGetter> state, IModContext<ISkyrimMod, ISkyrimModGetter, IPlacedObject, IPlacedObjectGetter> door)
        {
            // Only update the placement
            srexDoors.TryGetValue(door.Record.FormKey, out var value);
            if (value is null) return;

            Placement placement = new();
            if (door.Record.Placement is not null)
                placement = new()
                {
                    Position = door.Record.Placement.Position,
                    Rotation = door.Record.Placement.Rotation
                };

            EnableParent enableParent = new();
            if (door.Record.EnableParent is not null)
                enableParent = new()
                {
                    Flags = door.Record.EnableParent.Flags,
                    Reference = door.Record.EnableParent.Reference.AsSetter(),
                    Versioning = door.Record.EnableParent.Versioning
                };

            int majorFlags = door.Record.MajorRecordFlagsRaw;
            SkyrimMajorRecord.SkyrimMajorRecordFlag flags = door.Record.SkyrimMajorRecordFlags;
            IFormLink<ILocationGetter> location = door.Record.LocationReference.AsSetter();


            var placedState = value.GetOrAddAsOverride(state.PatchMod);
            if (placedState is null) return;

            // Only alter the placement, flags, Enable Parent, Flags and Location
            if (door.Record.Placement is not null)
                placedState.Placement = placement;

            if (door.Record.EnableParent is not null)
                placedState.EnableParent = enableParent;

            placedState.MajorRecordFlagsRaw = majorFlags;

            placedState.SkyrimMajorRecordFlags = flags;

            if (!location.IsNull)
                placedState.LocationReference = location.AsNullable();

            if (Settings.debug)
            {
                System.Console.WriteLine("Door found, already modified by SREX");
            }
        }


        internal static void MoveNavmeshDown(IPatcherState<ISkyrimMod, ISkyrimModGetter> state, IModContext<ISkyrimMod, ISkyrimModGetter, INavigationMesh, INavigationMeshGetter> navmeshContext)
        {
            // Get parent cell 
            navmeshContext.TryGetParentSimpleContext<ICellGetter>(out var cell);

            // Ignore null 
            if (cell is null || cell.Record is null || cell.Record.Grid is null) return;
            if (navmeshContext is null) return;

            // Get parent worldspace
            navmeshContext.TryGetParentSimpleContext<IWorldspaceGetter>(out var parent);
            if (parent is null || parent.Record is null) return;

            // Worldspaces
            if (parent.Record.FormKey.Equals(Skyrim.Worldspace.Tamriel.FormKey))
            {
                if (Settings.debug)
                    System.Console.WriteLine("Navmesh found in worldspace: " + navmeshContext.Record.FormKey);


                if (navmeshContext.Record.Data == null) return;

                // Find the lowest vertices in the navmeshContext
                float lowest = navmeshContext.Record.Data.Vertices[0].Z;
                foreach (var NavVertex in navmeshContext.Record.Data.Vertices)
                {
                    lowest = (NavVertex.Z < lowest) ? NavVertex.Z : lowest;
                }
                lowest += 30000;


                // Open/copy the Navmesh in the patch mod
                var navmeshState = navmeshContext.GetOrAddAsOverride(state.PatchMod);
                if (navmeshState is null) return;

                // Lower all vertices
                for (int i = 0; i < navmeshContext.Record.Data.Vertices.Count; i++)
                {
                    navmeshState.Data ??= new();

                    var oldPoint = navmeshState.Data.Vertices[i];
                    P3Float newPoint = new(oldPoint.X, oldPoint.Y, oldPoint.Z-lowest);

                    navmeshState.Data.Vertices[i] = newPoint;
                }
            }
        }


        /**
         * Fill in dictionaries of the valid cells, both in the city Worldspaces and the corresponding Tamriel cells
         */
        internal static void DoWorldspaceMapping(IPatcherState<ISkyrimMod, ISkyrimModGetter> state)
        {
            if (state == null) return;

            var cache = state.LinkCache;

            foreach (var cellContext in state.LoadOrder.PriorityOrder.Cell().WinningContextOverrides(cache))
            {
                // Ignore null
                if (cellContext is null || cellContext.Record is null) continue;

                var cell = cellContext.Record;

                // Filter out interior cells
                if (cell.Flags.HasFlag(Cell.Flag.IsInteriorCell)) continue;

                // Handle persistent cells in the city worldspaces
                if (persistentWorldspaceCells.Contains(cell.FormKey)) //cell.MajorFlags.HasFlag(Cell.MajorFlag.Persistent)
                {
                    worldspacesPersistentCellContexts.TryAdd(cell.FormKey, cellContext);
                    continue;
                }

                // Tamriel Persistent Cell
                if (tamrielPersistentCellContext is null
                    && cellContext.Record.FormKey.Equals(tamrielPersistentCell.FormKey))
                {
                    tamrielPersistentCellContext = cellContext;

                    System.Console.WriteLine("Found Tamriel persistent cell! " + tamrielPersistentCellContext.Record.FormKey);
                    continue;
                }

                // Filter out cells with no Grid
                if (cell.Grid is null) continue;

                // Try getting the worldspace
                if (!cellContext.TryGetParent<IWorldspaceGetter>(out var worldspace)) continue;

                // Tamriel worldspace
                if (worldspace.FormKey.Equals(Skyrim.Worldspace.Tamriel.FormKey))
                {
                    bool test = tamrielCellGrids.TryAdd(cell.Grid.Point, cellContext);

                    if (Settings.debug && !test)
                        System.Console.WriteLine("Duplicate cell found at " + cell.Grid.Point.X + "," + cell.Grid.Point.Y);
                }
                // Another of the accepted worldspaces
                else if (worldspacesToMove.Contains(worldspace.FormKey))
                {
                    originalCellGrid.TryAdd(new Tuple<P2Int, FormKey>(cell.Grid.Point, cell.FormKey), cellContext);
                    
                    if(!originalCells.Contains(cell.Grid.Point))
                        originalCells.Add(cell.Grid.Point);
                }
            }
        }


        /**
         * Check for records already handled in the previous patch plugin
         */
        internal static bool CheckAlreadyPatched(IPatcherState<ISkyrimMod, ISkyrimModGetter> state,
                                                    IModContext<ISkyrimMod, ISkyrimModGetter, IPlaced, IPlacedGetter> placed,
                                                    ILinkCache cache)
        {
            // Get the first 2 contexts for that placed object
            var allContexts = cache.ResolveAllSimpleContexts<IPlacedGetter>(placed.Record.FormKey).Take(2);

            // Skip the patch mod and get the first context before the patch mod that modified the record
            var firstRecord = allContexts.Skip(1).First();

            // If the last override isn't a patch or SREX, ignore it, synthesis patched it first (mod added object)
            if (!firstRecord.ModKey.FileName.String.Contains("SREX AIO -") && !firstRecord.ModKey.FileName.String.Contains("SR Exterior Cities")) return false;


            // Try to get the actual mod from the ESP name
            if (state.LoadOrder.TryGetValue(firstRecord.ModKey.FileName.String, out var lastoverride))
            {
                if (lastoverride.Mod is null) return false;

                if (Settings.debug)
                    System.Console.WriteLine("last override is: " + lastoverride.FileName);

                // Retrieve ALL mod contexts
                allContexts = cache.ResolveAllSimpleContexts<IPlacedGetter>(placed.Record.FormKey);

                // Ignore if there are only 2 masters, patch mod + original record (record is from a new mod that hasn't been patched until synthesis)
                if (allContexts.Count() <= 2)
                {
                    return false;
                }

                // Get the list of masters from the last override
                List<String> masters = new();
                foreach (var mod in lastoverride.Mod.ModHeader.MasterReferences)
                {
                    masters.Add(mod.Master.Name.ToLower());
                    //System.Console.WriteLine("master: " + mod.Master.Name.ToLower());
                }

                // Find the last overriding context that isn't SREX or a SREX patch
                // Skip the patch mod and the last override
                foreach (var context in allContexts.Skip(2)) 
                {
                    //System.Console.Write("    record was previously edited by: " + context.ModKey.Name.ToLower());
                    if (!context.ModKey.Name.ToLower().Contains("SREX AIO") && !context.ModKey.Name.ToLower().Contains("SR Exterior Cities"))
                    {
                        //System.Console.Write(" (this one is not a SREX patch) ");

                        // If the last override before SREX is a master to the last patch
                        if (masters.Contains(context.ModKey.Name.ToLower()))
                        {
                            // System.Console.Write(" and it was found as a master of the last override\n");

                            // Remove the record from the patch mod
                            return true;
                        }
                        // Otherwise, leave it, the record was modified
                        else
                        {
                            //Do nothing
                            return false;
                        }
                    }
                }
            }

            return false;
        }


        /* =================================================== \\
        || --------------------------------------------------- ||
        ||                                                     ||
        ||                     RUN PATCHER                     ||
        ||                                                     ||
        || --------------------------------------------------- ||
        \\ =================================================== */

        public static Lazy<Settings> _settings = null!;
        public static Settings Settings => _settings.Value;

        public static async Task<int> Main(string[] args)
        {
            return await SynthesisPipeline.Instance
                .AddPatch<ISkyrimMod, ISkyrimModGetter>(RunPatch)
                .SetAutogeneratedSettings("Settings", "settings.json", out _settings)
                .SetTypicalOpen(GameRelease.SkyrimSE, "SynthesisSREX.esp")
                .Run(args);
        }

        public static void RunPatch(IPatcherState<ISkyrimMod, ISkyrimModGetter> state)
        {
            /* --------------------------------------------------- \
            |                   INITIALISATION                     |
            \ --------------------------------------------------- */

            /// Variables and initialisation
            // Create a link cache
            ILinkCache cache = state.LoadOrder.ToImmutableLinkCache();//state.LinkCache;


            // Try to get the main mod
            if (state.LoadOrder.TryGetValue("SR Exterior Cities.esp", out var srexMainTmp))
            {
                srexMain = srexMainTmp.ModKey;
                System.Console.WriteLine("Main SE Exterior plugin detected!");

                srexModExists = true;

                // Add it as master
                MasterReference m = new() { Master = srexMain, FileSize = 0 };
                state.PatchMod.ModHeader.MasterReferences.Add(m);
            }
            else
            {
                System.Console.WriteLine("ERROR: Main SE Exterior plugin not detected!");
                return;
            }

            // Should not happen to be null here
            if (srexMainTmp is null || srexMainTmp.Mod is null) return;

            // Create a list of formkeys from SREX main
            HashSet<FormKey> formKeys = new HashSet<FormKey>();
            foreach (var fl  in srexMainTmp.Mod.EnumerateFormLinks())
            {
                formKeys.Add(fl.FormKey);
            }

            if (Settings.checkLO)
            {
                LinkedList<String> AllSREXMasters = new();
                System.Console.WriteLine("Checking SREX patch order...");
                foreach (var mod in state.LoadOrder.ListedOrder)
                {
                    // Ignore if not a patch
                    if (!mod.FileName.Contains("SREX AIO - ")) continue;
                    if(mod is null) continue;
                    if(mod.Mod is null) continue;

                    foreach (var master in mod.Mod.ModHeader.MasterReferences)
                    {
                        if (vanillaModKeys.Contains(master.Master)) continue;
                        if (master.Master.FileName.String.Contains("SR Exterior Cities")) continue;
                        if (master.Master.FileName.String.Contains("ccqdrsse001-survivalmode")) continue;
                        if (master.Master.FileName.String.Contains("ccbgssse037-curios")) continue;

                        if (!AllSREXMasters.Contains(master.Master.FileName.String.ToLower()))
                        {
                            if(Settings.debug)
                                System.Console.WriteLine("Master: " + master.Master.FileName);

                            AllSREXMasters.AddLast(master.Master.FileName.String.ToLower());
                        }
                    }
                }



                int i = 0;
                foreach (string modStr in AllSREXMasters)
                {
                    int j = 0;
                    if (state.LoadOrder.TryGetValue(modStr, out var tmpMod))
                    {
                        j = state.LoadOrder.ListedOrder.IndexOf(tmpMod);
                        if(Settings.debug)
                            System.Console.WriteLine(modStr + " is at index " + j + " and i = " + i);

                        if (j >= i)
                        {
                            i = j;
                        }
                        else
                        {
                            System.Console.WriteLine("");
                            System.Console.WriteLine("WARNING! Potential load order issue detected among SREX patches!");
                            System.Console.WriteLine("Load order recommendation: move patches to fit the order of the mods they patch.");
                            System.Console.Write("Mod A.esp\n" +
                                "Mod B\n" +
                                "Mod C\n" +
                                "SR Exterior Cities.esp\n" +
                                "SREX AIO - Mod A.esp\n" +
                                "SREX AIO - Mod B.esp\n" +
                                "SREX AIO - Mod C.esp\n");
                            System.Console.WriteLine("");

                            break;
                        }
                    }
                    else
                    {
                        System.Console.WriteLine("CRITICAL ERROR! Detected missing mod required by SREX patch: " + modStr + ". " +
                            "Remove patches for mods you do not have from your load order.");
                        return;
                    }
                }
            }


            if (Settings.debug)
                System.Console.WriteLine("Found formkeys in srex: " + formKeys.Count);


            // Make sure SREX main plugin is set as master
            foreach (var fl in srexMainTmp.Mod.Statics)
                state.PatchMod.Statics.GetOrAddAsOverride(fl);

            /// Mapping out all relevant cells in Tamriel and other worldspaces 
            System.Console.WriteLine("Mapping out the worldspaces...");
            DoWorldspaceMapping(state);
            System.Console.WriteLine("All worldspaces mapped!");


            /* --------------------------------------------------- \
            |             FORM LOADORDERS TO CONSIDER              |
            \ --------------------------------------------------- */


            IEnumerable<IModContext<ISkyrimMod, ISkyrimModGetter, IPlacedObject, IPlacedObjectGetter>> loadOrderToConsiderForObjects;
            IEnumerable<IModContext<ISkyrimMod, ISkyrimModGetter, IPlacedNpc, IPlacedNpcGetter>> loadOrderToConsiderForNPCs;
            IEnumerable<IModContext<ISkyrimMod, ISkyrimModGetter, IAPlacedTrap, IAPlacedTrapGetter>> loadOrderToConsiderForHazards;

            var modsWithoutSREXPatches = state.LoadOrder.PriorityOrder.Where(x => !x.ModKey.FileName.String.Contains("SREX AIO", StringComparison.Ordinal));

            loadOrderToConsiderForObjects = modsWithoutSREXPatches.PlacedObject().WinningContextOverrides(cache);
            loadOrderToConsiderForNPCs = modsWithoutSREXPatches.PlacedNpc().WinningContextOverrides(cache);
            loadOrderToConsiderForHazards = modsWithoutSREXPatches.APlacedTrap().WinningContextOverrides(cache);

            // Exclude the main plugin too
            loadOrderToConsiderForObjects = state.LoadOrder.PriorityOrder
                .Where(x => !x.ModKey.FileName.String.Contains("SREX AIO", StringComparison.Ordinal) && !x.ModKey.Equals(srexMain))
                .PlacedObject().WinningContextOverrides(state.LinkCache);


            /* --------------------------------------------------- \
            |                    MOVE OBJECTS                      |
            \ --------------------------------------------------- */

            /// OBJECTS
            System.Console.WriteLine("Moving objects...");
            List<IModContext<ISkyrimMod, ISkyrimModGetter, IPlacedObject, IPlacedObjectGetter>> movedObjects = new();
            foreach (var placed in loadOrderToConsiderForObjects)
            {
                // Remember mod-added Tamriel objects that may be stand-ins for city objects
                if (Settings.disableTamrielDuplicates)
                    IndexTamrielModObject(placed);

                // Ignore occlusion planes
                if (Settings.ignoreOcclusion && placed.Record.Base.FormKey.Equals(Skyrim.Static.PlaneMarker.FormKey))
                {
                    if (Settings.debug)
                        System.Console.WriteLine("Occlusion plane ignored in worldspace!");
                    continue;
                }

                // Ignore blacklisted doors
                if (doorsToExclude.Contains(placed.Record.FormKey)) continue;

                // If SREX is winning the conflict
                // if (placed.ModKey.Equals(srexMain))
                if (formKeys.Contains(placed.Record.FormKey)) 
                {
                    // If the second to last winning mod is vanilla
                    if(vanillaModKeys.Contains(placed.ModKey))
                    {
                        // Don't move it
                    }
                    // If the second to last is NOT vanilla (aka modified by another mod)
                    else
                    {
                        // Move
                        MoveObject(state, placed, movedObjects);
                    }
                }
                // Else if the winning mod is Vanilla (aka modified by another mod)
                else if (vanillaModKeys.Contains(placed.ModKey))
                {
                    // Don't move it
                }
                // Else, the winning mod is NOT Vanilla
                else
                {
                    // Move it
                    MoveObject(state, placed, movedObjects);
                }
            }
            System.Console.WriteLine("All done moving objects!");
            System.Console.WriteLine("Moved " + nbTotal + " objects (" + nbPersistTotal + " persistent + " + nbTempTotal + " temporary objects)");

            if (Settings.disableTamrielDuplicates)
            {
                System.Console.WriteLine("Disabling Tamriel duplicates of moved objects...");
                int nbDisabled = DisableTamrielDuplicates(state, cache, movedObjects);
                System.Console.WriteLine("Disabled " + nbDisabled + " Tamriel duplicates");
            }

            // Reset counters
            nbTotal = 0;
            nbTempTotal = 0;
            nbPersistTotal = 0;

            /// NPCs
            System.Console.WriteLine("Moving NPCs...");
            foreach (var placed in loadOrderToConsiderForNPCs)
            {

                // If SREX is winning the conflict
                if (formKeys.Contains(placed.Record.FormKey))
                {
                    // If the second to last winning mod is vanilla
                    if (vanillaModKeys.Contains(placed.ModKey))
                    {
                        // Don't move it
                    }
                    // If the second to last is NOT vanilla (aka modified by another mod)
                    else
                    {
                        // Move
                        DoSimpleMove(state, placed);
                    }
                }
                // Else if the winning mod is Vanilla (aka modified by another mod)
                else if (vanillaModKeys.Contains(placed.ModKey))
                {
                    // Don't move it
                }
                // Else, the winning mod is NOT Vanilla
                else
                {
                    // Move it
                    DoSimpleMove(state, placed);
                }
            }
            System.Console.WriteLine("All done moving NPCs!");
            System.Console.WriteLine("Moved " + nbTotal + " NPCs (" + nbPersistTotal + " persistent + " + nbTempTotal + " temporary NPCs)");


            // Reset counters
            nbTotal = 0;
            nbTempTotal = 0;
            nbPersistTotal = 0;


            /// HAZARDS (traps etc)
            System.Console.WriteLine("Moving Hazards...");
            foreach (var placed in loadOrderToConsiderForHazards)
            {
                // If SREX is winning the conflict
                if (formKeys.Contains(placed.Record.FormKey))
                {
                    // If the second to last winning mod is vanilla
                    if (vanillaModKeys.Contains(placed.ModKey))
                    {
                        // Don't move it
                    }
                    // If the second to last is NOT vanilla (aka modified by another mod)
                    else
                    {
                        // Move
                        DoSimpleMove(state, placed);
                    }
                }
                // Else if the winning mod is Vanilla (aka modified by another mod)
                else if (vanillaModKeys.Contains(placed.ModKey))
                {
                    // Don't move it
                }
                // Else, the winning mod is NOT Vanilla
                else
                {
                    // Move it
                    DoSimpleMove(state, placed);
                }
            }
            System.Console.WriteLine("All done moving Hazards!");
            System.Console.WriteLine("Moved " + nbTotal + " hazards (" + nbPersistTotal + " persistent + " + nbTempTotal + " temporary hazards)");



            /* =================================================== \\
            || --------------------------------------------------- ||
            ||                                                     ||
            ||             NAVMESH (ONLY FOR PATCHMAKERS)          ||
            ||                                                     ||
            || --------------------------------------------------- ||
            \\ =================================================== */

            /// Navmeshes
            if (Settings.enableNavmeshEdit)
            {
                NavmeshMapping mapping = new();

                Dictionary<FormKey, IModContext<ISkyrimMod, ISkyrimModGetter, INavigationMesh, INavigationMeshGetter>> SREXGridNavmeshes = new();

                // Find all navmeshes by the SREX formIDs
                foreach (var navmesh in state.LoadOrder.PriorityOrder.Where(x => x.ModKey.Equals(srexMain)).NavigationMesh().WinningContextOverrides(state.LinkCache))
                {
                    // Get parent worldspace
                    navmesh.TryGetParentSimpleContext<IWorldspaceGetter>(out var parent);

                    // Ignore it the parent is null or if it is not Tamriel
                    if (parent is null || parent.Record is null || !parent.Record.FormKey.Equals(Skyrim.Worldspace.Tamriel.FormKey)) continue;

                    SREXGridNavmeshes.TryAdd(navmesh.Record.FormKey, navmesh);
                }


                if(Settings.moveNavmeshes)
                {
                    // Only consider winning overrides that are in SREX or a patch
                    var loadorder = state.LoadOrder.PriorityOrder.NavigationMesh().WinningContextOverrides(state.LinkCache)
                                        .Where(x => /*x.ModKey.Equals(srexMain) || vanillaModKeys.Contains(x.ModKey)*/
                                                    x.ModKey.Equals(srexMain) || x.ModKey.FileName.String.Contains("SREX AIO", StringComparison.Ordinal));


                    Dictionary<Tuple<P2Int, FormKey>, INavigationMesh> originalNavmeshes = new();
                    Dictionary<Tuple<P2Int, FormKey>, INavigationMesh> srexNavmeshes = new();


                    System.Console.WriteLine("Moving existing navmeshes from SREX Main under the map...");
                    // Move SR Exterior Cities navmeshes down
                    foreach (var navmesh in loadorder)
                    {
                        // Determine if the placed object should be moved
                        var contexts = state.LinkCache.ResolveAllContexts<IPlaced, IPlacedGetter>(navmesh.Record.FormKey);
                        var modkeys = contexts.Select(x => x.ModKey).Reverse();

                        // Don't move the vanilla ones
                        if(vanillaModKeys.Contains(modkeys.First()))
                        {
                            continue;
                        }

                        MoveNavmeshDown(state, navmesh);
                    }
                    System.Console.WriteLine("Done moving!");
                }
                


                // Create a new navmesh from the interior worldspace (or move it)
                var loadorderForNavmeshes = state.LoadOrder.PriorityOrder.NavigationMesh().WinningContextOverrides(state.LinkCache)
                    .Where(x => !x.ModKey.Equals(srexMain)  && !x.ModKey.FileName.String.Contains("SREX AIO", StringComparison.Ordinal));
                foreach (var navmesh in loadorderForNavmeshes)
                //foreach (var navmesh in state.LoadOrder.PriorityOrder.NavigationMesh().WinningContextOverrides(state.LinkCache))
                {
                    // Get parent cell 
                    navmesh.TryGetParentSimpleContext<ICellGetter>(out var cell);

                    // Ignore null 
                    if (cell is null || cell.Record is null || cell.Record.Grid is null) continue;
                    if (navmesh is null) continue;

                    // Get parent worldspace
                    navmesh.TryGetParentSimpleContext<IWorldspaceGetter>(out var parent);
                    if (parent is null || parent.Record is null) continue;

                    // If the navmesh is in a worldspace to move
                    if (worldspacesToMove.Contains(parent.Record.FormKey))
                    {
                        if (Settings.debug)
                            System.Console.WriteLine("Navmesh found in worldspace: " + navmesh.Record.FormKey);

                        
                        // If the second to last winning mod is vanilla, ignore that navmesh
                        if (vanillaModKeys.Contains(navmesh.ModKey)) continue;

                        // Overwrite SREX navmesh if it exists in the mapping
                        if (mapping.NavmeshMap.TryGetValue(navmesh.Record.FormKey, out var newFormKeyFromMapping))
                        {
                            // Get the SREX navmesh context
                            if (!SREXGridNavmeshes.TryGetValue(newFormKeyFromMapping, out var navmeshContext)) continue;

                            // Get the SREX navmesh to overwrite
                            var navmeshOverwrite = navmeshContext.GetOrAddAsOverride(state.PatchMod);

                            if (navmeshOverwrite is not null && navmeshOverwrite.Data is not null)
                            {
                                var x = navmesh.Record.DeepCopy();

                                var parentWorldspace = navmeshOverwrite.Data.Parent;

                                navmeshOverwrite.Data = x.Data;
                                if (navmeshOverwrite.Data is not null) 
                                    navmeshOverwrite.Data.Parent = parentWorldspace;

                                navmeshOverwrite.EditorID = x.EditorID;
                                navmeshOverwrite.MajorFlags = x.MajorFlags;
                                navmeshOverwrite.NNAM = x.NNAM;
                                navmeshOverwrite.ONAM = x.ONAM;
                                navmeshOverwrite.PNAM = x.PNAM;
                                navmeshOverwrite.SkyrimMajorRecordFlags = x.SkyrimMajorRecordFlags;


                                //if (Settings.debug)
                                    System.Console.WriteLine("     Navmesh: " + navmeshOverwrite.FormKey + " overwritten by " + navmesh.Record.FormKey);
                            }
                        }

                        // Otherwise, copy the navmesh as new record
                        else
                        {
                            // Open/copy the Navmesh in the patch mod
                            var navmeshState = navmesh.GetOrAddAsOverride(state.PatchMod);
                            if (navmeshState is null) continue;

                            // Make a copy of the navmeshContext and place it in the right worldspace
                            var navcopy = navmeshState.Duplicate(state.PatchMod.GetNextFormKey());
                            if (navcopy is null || navcopy.Data is null || navcopy.Data.Parent is null)
                            {
                                // Do nothing if null
                                continue;
                            }

                            // Create a Navmesh parent object
                            // WARNING: the Y comes first, then X!
                            P2Int16 p = new((short)cell.Record.Grid.Point.Y, (short)cell.Record.Grid.Point.X);

                            WorldspaceNavmeshParent tamrielasaparent = new() { Coordinates = p, Parent = Skyrim.Worldspace.Tamriel };
                            navcopy.Data.Parent = tamrielasaparent;


                            // Get the relevant cells
                            if (!tamrielCellGrids.TryGetValue(cell.Record.Grid.Point, out var tamrielCellContext)) continue;

                            var tamriel = tamrielCellContext.GetOrAddAsOverride(state.PatchMod);
                            if (tamriel is null) continue;

                            // Add the copy to Tamriel
                            tamriel.NavigationMeshes.Add(navcopy);

                            if (Settings.debug)
                                System.Console.WriteLine("     Navmesh copied, copy placed in Tamriel");

                        }

                        nbTotal++;
                    }
                }

                if (Settings.enableNavmeshEdit)
                    System.Console.WriteLine("Copied " + nbTotal + " Navmeshes into the Tamriel worldspace");

            }


            /* --------------------------------------------------- \
            |            DIALOGUE CONDITIONS / LOCATIONS           |
            \ --------------------------------------------------- */

            if (Settings.fixWorldspaceConditions)
            {
                System.Console.WriteLine("Fixing city worldspace dialogue conditions...");
                FixWorldspaceConditions(state, cache);
            }

            // After every pass that may add Tamriel cells to the patch
            if (Settings.forwardCellLocations)
            {
                System.Console.WriteLine("Forwarding cell locations...");
                ForwardCellLocations(state, cache);
            }


            System.Console.WriteLine("All done patching!");

            /* =================================================== \\
            || --------------------------------------------------- ||
            ||                                                     ||
            ||                       CLEANUP                       ||
            ||                                                     ||
            || --------------------------------------------------- ||
            \\ =================================================== */

            if (Settings.checkPatches)
            {
                System.Console.WriteLine("Cleaning up records already properly handled in SREX patches...");

                ConcurrentBag<FormKey> objectsToRemove = new ConcurrentBag<FormKey>();
                ConcurrentBag<FormKey> npcsToRemove = new ConcurrentBag<FormKey>();
                ConcurrentBag<FormKey> trapsToRemove = new ConcurrentBag<FormKey>();

                Action[] loops = new Action[]
                {
                    () =>
                    {
                        Parallel.ForEach(state.LoadOrder.PriorityOrder.PlacedObject().WinningContextOverrides(cache),
                            placed =>
                            {
                                // Ignore null
                                if (placed is null) return;

                                // Only consider records in the patch mod
                                if (!placed.ModKey.Equals(state.PatchMod.ModKey)) return;

                                // Remove stuff already patched
                                if (CheckAlreadyPatched(state, placed, cache))
                                    objectsToRemove.Add(placed.Record.FormKey);
                            });
                    },
                    () =>
                    {
                        Parallel.ForEach(state.LoadOrder.PriorityOrder.PlacedNpc().WinningContextOverrides(cache),
                            placed =>
                            {
                                // Ignore null
                                if (placed is null) return;

                                // Only consider records in the patch mod
                                if (!placed.ModKey.Equals(state.PatchMod.ModKey)) return;

                                // Remove stuff already patched
                                if (CheckAlreadyPatched(state, placed, cache))
                                    npcsToRemove.Add(placed.Record.FormKey);
                            });
                    },
                    () =>
                    {
                        Parallel.ForEach(state.LoadOrder.PriorityOrder.APlacedTrap().WinningContextOverrides(cache),
                            placed =>
                            {
                                // Ignore null
                                if (placed is null) return;

                                // Only consider records in the patch mod
                                if (!placed.ModKey.Equals(state.PatchMod.ModKey)) return;

                                // Remove stuff already patched
                                if (CheckAlreadyPatched(state, placed, cache))
                                    trapsToRemove.Add(placed.Record.FormKey);
                            });
                    }
                };

                // Run the threads concurrently
                Parallel.Invoke(loops);

                // Merge the results
                HashSet<FormKey> recordsToRemove = new HashSet<FormKey>();
                recordsToRemove.UnionWith(objectsToRemove);
                recordsToRemove.UnionWith(npcsToRemove);
                recordsToRemove.UnionWith(trapsToRemove);


                // Remove the records from the patch
                foreach (var o in recordsToRemove)
                {
                    state.PatchMod.Remove<IPlaced>(o);
                }
                System.Console.WriteLine("Found all records already handled in SREX patches! Total count to remove: " + recordsToRemove.Count);

            }

            /*
            HashSet<FormKey> objectsToRemove = new HashSet<FormKey>();  
            foreach (var placed in state.LoadOrder.PriorityOrder.PlacedObject().WinningContextOverrides(cache))
            {
                // Ignore null
                if (placed is null) continue;
                // Only consider records in the patch mod
                if (!placed.ModKey.Equals(state.PatchMod.ModKey)) continue;

                // Remove stuff already patched
                if (CheckAlreadyPatched(state, placed, cache))
                {
                    objectsToRemove.Add(placed.Record.FormKey);
                }
            }
            foreach (var placed in state.LoadOrder.PriorityOrder.PlacedNpc().WinningContextOverrides(cache))
            {
                // Ignore null
                if (placed is null) continue;
                // Only consider records in the patch mod
                if (!placed.ModKey.Equals(state.PatchMod.ModKey)) continue;

                if (CheckAlreadyPatched(state, placed, cache))
                {
                    objectsToRemove.Add(placed.Record.FormKey);
                }
            }
            foreach (var placed in state.LoadOrder.PriorityOrder.APlacedTrap().WinningContextOverrides(cache))
            {
                // Ignore null
                if (placed is null) continue;
                // Only consider records in the patch mod
                if (!placed.ModKey.Equals(state.PatchMod.ModKey)) continue;

                if (CheckAlreadyPatched(state, placed, cache))
                {
                    objectsToRemove.Add(placed.Record.FormKey);
                }
            }*/


            System.Console.WriteLine("Fixing door links");
            foreach (var placed in state.LoadOrder.PriorityOrder.Where(x => x.ModKey == state.PatchMod.ModKey).PlacedObject().WinningContextOverrides(cache))
            {
                if (placed is null) continue;

                var door = placed.Record.Base.TryResolve<IDoorGetter>(cache);
                if (door is null) continue;

                var placedState = placed.GetOrAddAsOverride(state.PatchMod);
                if (placedState.NavigationDoorLink is null) continue;

                NavmeshMapping mapping = new();
                if (mapping.NavmeshMap.TryGetValue(placedState.NavigationDoorLink.NavMesh.FormKey, out var newNavmesh))
                {
                    if(cache.TryResolve<INavigationMeshGetter>(newNavmesh, out var nav))
                    {
                        placedState.NavigationDoorLink.NavMesh = nav.ToLink();
                    }
                }
            }

            System.Console.WriteLine("Done!");
        }
    }
}
