using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using AlienRace;
using HarmonyLib;
using RandomPlus;
using RimWorld;
using Verse;

namespace FasterRandomPlus.Source
{
    public static class OptimizedRandomSettings
    {
        private static bool endedByLimit;
        private static Action<Pawn, PawnGenerationRequest> genAge;
        private static Action<Pawn, PawnGenerationRequest> genTraits;
        private static Action<Pawn, PawnGenerationRequest> genSkills;
        private static Action<Pawn, PawnGenerationRequest> genHealth;
        private static Action<Pawn, PawnGenerationRequest> genBodyType;
        private static Action<Pawn, XenotypeDef, PawnGenerationRequest> genGenes;
        private static Func<List<Pawn>> getStartingPawns;

        // private static MutantDef forcedMutant;
        // private static bool preserveForcedMutant;

        public static int randomRerollCounter = 0;
        public static List<PawnFilter> pawnFilterList = new List<PawnFilter>();
        private static PawnFilter pawnFilter;
        private static PawnGenerationRequest req;

        private static readonly MethodInfo MiGeneratePawnRelations =
            typeof(PawnGenerator).GetMethod("GeneratePawnRelations", BindingFlags.NonPublic | BindingFlags.Static);

        private static readonly FieldInfo MinAgeForAdulthood =
            AccessTools.Field(typeof(PawnBioAndNameGenerator), "MinAgeForAdulthood");

        private static readonly MethodInfo MiGetMinAgeForAdulthood =
            Type.GetType("AlienRace.HarmonyPatches, AlienRace")
                ?.GetMethod(
                    "GetMinAgeForAdulthood",
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new[] { typeof(Pawn), typeof(float) },
                    null
                );

        public static bool SelectAny = false;

        public static PawnFilter PawnFilter
        {
            get => pawnFilter;
            set => pawnFilter = value;
        }
        
        static readonly BackstoryCategoryFilter FRP_NewbornCategoryGroup = new BackstoryCategoryFilter {
            categories = new List<string> { "Newborn" }, commonality = 1f
        };

        static readonly BackstoryCategoryFilter FRP_FallbackCategoryGroup = new BackstoryCategoryFilter {
            categories = new List<string> { "Civil" }, commonality = 1f
        };

        private static WorkTags requiredWorkTags;
        private static List<Pawn> pawns;
        private static Pawn pawn;
        private static Faction faction;
        private static BackstoryDef cachedChildBs;
        private static BackstoryDef cachedAdultBs;
        private static Dictionary<(XenotypeDef, Gender), Name> cachedName;
        private static XenotypeDef xen;

        private static ScenPart_PawnFilter_Age agePart;
        private static ScenPart_ForcedTrait[] traitPart;
        private static ScenPart_ForcedHediff[] hediffPart;
        
        private static int traitBlockCount;
        private static bool skipTraitBlockCheck;
        private static BackstoryDef tempChildBs;
        internal static bool stepping;
        private static bool killed;
        
        // 건강 필터에 항목 추가. 원본 RandomPlus의 값과 겹치지 않게 100을 씀
        internal const PawnFilter.HealthOptions ForcedHealthOnly = (PawnFilter.HealthOptions)100;
        private static PawnKindDef forcedHealthKind;
        private static readonly HashSet<HediffDef> forcedHealth = new HashSet<HediffDef>();
        
        #region Debug
        
        static int bioFailCount = 0; //bioFail시 상승, 백스토리 변경 시 초기화
        static int noPositiveGainCount = 0; //스킬 레벨 필터 불만족 시 스킬게인이 없는 백스토리일 경우 상승, 백스토리 변경 시 초기화
        static int skillRerollCount = 0; //스킬 레벨 필터 불만족 시 상승, 스킬 레벨 필터에서 백스토리 변경 또는 다른 필터 불만족 시 초기화
        static int cacheCount1 = 0;
        static int cacheCount2 = 0;
        static int genderCount = 0;
        static int ageCount = 0;
        static int traitCount = 0;
        static int skillCount = 0;
        static int abilitiesCount = 0;
        static int workCount = 0;
        static int healthCount = 0;
        static int passionCount = 0;
        static int finalCount = 0;

        private static readonly Stopwatch swFirst = new Stopwatch();
        private static readonly Stopwatch swCaching = new Stopwatch();
        private static readonly Stopwatch swGender = new Stopwatch();
        private static readonly Stopwatch swAge = new Stopwatch();
        private static readonly Stopwatch swRandomize = new Stopwatch();
        private static readonly Stopwatch swTraits = new Stopwatch();
        private static readonly Stopwatch swHealth = new Stopwatch();
        private static readonly Stopwatch swGene = new Stopwatch();
        private static readonly Stopwatch swSkills = new Stopwatch();
        private static readonly Stopwatch swAbilities = new Stopwatch();
        private static readonly Stopwatch swRedress = new Stopwatch();
        private static readonly Stopwatch swRelations = new Stopwatch();
        private static readonly Stopwatch swWork = new Stopwatch();
        private static readonly Stopwatch swPassion = new Stopwatch();
        private static readonly Stopwatch swStyle = new Stopwatch();
        private static readonly Stopwatch swFinalNotify = new Stopwatch();
        private static readonly Stopwatch swTotal = new Stopwatch();
        private static readonly Stopwatch swVanilla = new Stopwatch();

        private static double totalRandomize, totalCaching;
        private static double totalAge, totalTraits, totalHealth, totalGene;
        private static double totalSkills, totalRedress, totalRelations, totalOverall;
        private static double totalWork, totalPassion, totalStyle, totalFinalNotify;
        private static double totalAbilities, totalGender, vanilla;
        private static int countRuns;

        #endregion

        public static void Init()
        {
            pawnFilter = new PawnFilter();
            randomRerollCounter = 0;

            try
            {
                var miAge = typeof(PawnGenerator).GetMethod("GenerateRandomAge",
                    BindingFlags.NonPublic | BindingFlags.Static);
                var miTrait =
                    typeof(PawnGenerator).GetMethod("GenerateTraits", BindingFlags.NonPublic | BindingFlags.Static);
                var miSkill =
                    typeof(PawnGenerator).GetMethod("GenerateSkills", BindingFlags.NonPublic | BindingFlags.Static);
                var miHealth = typeof(PawnGenerator).GetMethod("GenerateInitialHediffs",
                    BindingFlags.NonPublic | BindingFlags.Static);
                var miBody =
                    typeof(PawnGenerator).GetMethod("GenerateBodyType", BindingFlags.NonPublic | BindingFlags.Static);
                var miGene =
                    typeof(PawnGenerator).GetMethod("GenerateGenes", BindingFlags.NonPublic | BindingFlags.Static);
                var piStart = typeof(StartingPawnUtility).GetProperty("StartingAndOptionalPawns",
                    BindingFlags.NonPublic | BindingFlags.Static);

                genAge = (Action<Pawn, PawnGenerationRequest>)Delegate.CreateDelegate(
                    typeof(Action<Pawn, PawnGenerationRequest>), miAge);
                genTraits = (Action<Pawn, PawnGenerationRequest>)Delegate.CreateDelegate(
                    typeof(Action<Pawn, PawnGenerationRequest>), miTrait);
                genSkills = (Action<Pawn, PawnGenerationRequest>)Delegate.CreateDelegate(
                    typeof(Action<Pawn, PawnGenerationRequest>), miSkill);
                genHealth = (Action<Pawn, PawnGenerationRequest>)Delegate.CreateDelegate(
                    typeof(Action<Pawn, PawnGenerationRequest>), miHealth);
                genBodyType =
                    (Action<Pawn, PawnGenerationRequest>)Delegate.CreateDelegate(
                        typeof(Action<Pawn, PawnGenerationRequest>), miBody);
                genGenes = (Action<Pawn, XenotypeDef, PawnGenerationRequest>)Delegate.CreateDelegate(
                    typeof(Action<Pawn, XenotypeDef, PawnGenerationRequest>), miGene);

                getStartingPawns = () => (List<Pawn>)piStart.GetValue(null, null);
            }
            catch (Exception ex)
            {
                Log.Error("RandomPlus: Failed to init delegates: " + ex.Message);
            }
        }
        
        public static void BeginReroll(int pawnIndex, int limit)
        {
            swTotal.Restart();
            
            bioFailCount = 0;
            noPositiveGainCount = 0;
            skillRerollCount = 0;

            cacheCount1 = 0;
            cacheCount2 = 0;
            genderCount = 0;
            ageCount = 0;
            traitCount = 0;
            skillCount = 0;
            abilitiesCount = 0;
            workCount = 0;
            healthCount = 0;
            passionCount = 0;
            finalCount = 0;
            endedByLimit = false;
            
            requiredWorkTags = WorkTags.None;
            foreach (var tc in pawnFilter.Traits)
            {
                var trait = tc?.trait;
                var td = trait?.def;
                if (td == null || tc.traitFilter != TraitContainer.TraitFilterType.Required) continue;

                requiredWorkTags |= td.requiredWorkTags;
            }

            foreach (var sc in pawnFilter.Skills)
            {
                if (sc == null) continue;

                bool requiresLevel = sc.MinValue > 0;
                bool requiresPassion = sc.Passion > Passion.None;
                if (!requiresLevel && !requiresPassion) continue;

                var sd = sc.SkillDef;
                if (sd == null) continue;

                requiredWorkTags |= RequiredTagsFromSkill(sd);
            }
            
            swFirst.Restart();
            pawns = getStartingPawns();
            pawn = pawns[pawnIndex];

            SpouseRelationUtility.Notify_PawnRegenerated(pawn);
            pawn = StartingPawnUtility.RandomizeInPlace(pawn);

            // randomRerollCounter++;
            req = StartingPawnUtility.GetGenerationRequest(StartingPawnUtility.PawnIndex(pawn));
            if (FasterRandomPlus.generatedRequest is PawnGenerationRequest actual
                && req.KindDef != pawn.kindDef && actual.KindDef == pawn.kindDef)
                req = actual;
            req.ValidateAndFix();
            
            // //mutant 관련
            // forcedMutant = null;
            // preserveForcedMutant = false;
            // if (ModsConfig.AnomalyActive)
            // {
            //     forcedMutant = req.ForcedMutant ?? req.KindDef?.mutant;
            //
            //     if (forcedMutant != null)
            //     {
            //         preserveForcedMutant = true;
            //     }
            //     else if (pawn != null && pawn.IsMutant && pawn.mutant != null)
            //     {
            //         forcedMutant = pawn.mutant.Def;
            //         preserveForcedMutant = forcedMutant != null;
            //     }
            // }
            
            faction = req.Faction
                              ?? (!Find.FactionManager.TryGetRandomNonColonyHumanlikeFaction(out var tmp, false, true)
                                  ? Faction.OfAncients
                                  : tmp);
            xen = ModsConfig.BiotechActive
                ? pawn.genes?.Xenotype ?? PawnGenerator.GetXenotypeForGeneratedPawn(req)
                : null;

            // Find.Scenario.Notify_NewPawnGenerating(pawn, req.Context);
            PawnBioAndNameGenerator.GiveAppropriateBioAndNameTo(pawn, faction.def, req, xen);
            cachedChildBs = pawn.story.GetBackstory(BackstorySlot.Childhood);
            cachedAdultBs = pawn.story.GetBackstory(BackstorySlot.Adulthood);
            cachedName = new Dictionary<(XenotypeDef, Gender), Name>();
            cachedName[(pawn.genes.Xenotype, pawn.gender)] = pawn.Name;

            agePart = Find.Scenario.AllParts.OfType<ScenPart_PawnFilter_Age>().FirstOrDefault();
            traitPart = Find.Scenario.AllParts.OfType<ScenPart_ForcedTrait>().ToArray();
            hediffPart = Find.Scenario.AllParts.OfType<ScenPart_ForcedHediff>().ToArray();
            traitBlockCount = 0;
            skipTraitBlockCheck = false;
            tempChildBs = null;
            
            swFirst.Stop();

            totalAge = totalTraits = totalSkills =
                totalHealth = totalGene = totalGender = totalAbilities =
                    totalWork = totalPassion = totalStyle = totalFinalNotify =
                        totalRedress = totalRelations = totalRandomize = totalOverall = 0;
        }
        
        internal static bool BlockKill(Pawn p)
        {
            if (!stepping || p != pawn) return false;

            killed = true;
            return true;
        }

        public static bool StepOnce()
        {
            try
            {
                randomRerollCounter++;
                if (randomRerollCounter > PawnFilter.RerollLimit)
                {
                    endedByLimit = true;
                    return true;
                }

                #region Backstory

                if (!CheckBackstoryIsSatisfied(cachedChildBs, cachedAdultBs, requiredWorkTags))
                {
                    cacheCount1++;
                    skillRerollCount = 0;
                    swCaching.Restart();
                    PawnBioAndNameGenerator.GiveAppropriateBioAndNameTo(pawn, faction.def, req, xen);
                    noPositiveGainCount = 0;
                    cachedChildBs = pawn.story.GetBackstory(BackstorySlot.Childhood);
                    cachedAdultBs = pawn.story.GetBackstory(BackstorySlot.Adulthood);
                    if (BlocksTraitFilter(cachedChildBs) || BlocksTraitFilter(cachedAdultBs))
                    {
                        if (++traitBlockCount >= 30) skipTraitBlockCheck = true;
                    }
                    else traitBlockCount = 0;
                    
                    swCaching.Stop();
                    totalCaching += swCaching.Elapsed.TotalMilliseconds;
                    if (randomRerollCounter >= PawnFilter.RerollLimit)
                    {
                        endedByLimit = true;
                        return true;
                    }
                    return false;
                }

                if (tempChildBs != null && pawn.story.GetBackstory(BackstorySlot.Childhood) == tempChildBs)
                {
                    pawn.story.Childhood = cachedChildBs;
                    pawn.story.Adulthood = cachedAdultBs;
                }
                tempChildBs = null;

                if (!CheckBackstoryIsSatisfied(pawn.story.GetBackstory(BackstorySlot.Childhood),
                        pawn.story.GetBackstory(BackstorySlot.Adulthood), requiredWorkTags))
                {
                    cacheCount2++;
                    pawn.story.Childhood = cachedChildBs;
                    pawn.story.Adulthood = cachedAdultBs;
                }

                if (IsAdult(pawn) && pawn.story.GetBackstory(BackstorySlot.Adulthood) == null)
                {
                    //성인인데 백스토리가 없는 경우 보정
                    if (cachedAdultBs != null)
                    {
                        //캐싱된 성인 백스토리가 있으면 덮어씀
                        pawn.story.Childhood = cachedChildBs;
                        pawn.story.Adulthood = cachedAdultBs;
                    }
                    else
                    {
                        //캐싱된 성인 백스토리가 없으면 셔플
                        SwapBackstoryWithShuffled(pawn, faction, req, xen);
                        if (CheckBackstoryIsSatisfied(pawn.story.GetBackstory(BackstorySlot.Childhood),
                                pawn.story.GetBackstory(BackstorySlot.Adulthood), requiredWorkTags))
                        {
                            //셔플 결과가 필터에 맞으면 새로 캐싱
                            cachedChildBs = pawn.story.GetBackstory(BackstorySlot.Childhood);
                            cachedAdultBs = pawn.story.GetBackstory(BackstorySlot.Adulthood);
                        }
                    }
                }
                else if (!IsAdult(pawn) && pawn.story.GetBackstory(BackstorySlot.Adulthood) != null)
                {
                    //어린이인데 성인 백스토리가 있는 경우 보정
                    pawn.story.Adulthood = null;
                }

                #endregion

                #region Gender

                swGender.Restart();
                var oldGender = pawn.gender;
                pawn.gender =
                    req.FixedGender
                    ?? req.KindDef.fixedGender
                    ?? (!pawn.RaceProps.hasGenders
                        ? Gender.None
                        : (pawn.RaceProps.forceGender != Gender.None
                            ? pawn.RaceProps.forceGender
                            : (Rand.Value >= 0.5f ? Gender.Female : Gender.Male)));

                swGender.Stop();
                totalGender += swGender.Elapsed.TotalMilliseconds;

                #endregion

                #region Age

                swAge.Restart();
                if (pawn.abilities == null) pawn.abilities = new Pawn_AbilityTracker(pawn);
                pawn.abilities.abilities.Clear();
                pawn.ageTracker = new Pawn_AgeTracker(pawn);
                genAge?.Invoke(pawn, req);
                if (agePart != null)
                {
                    for (int i = 0; i < 50 && !agePart.AllowPlayerStartingPawn(pawn, false, req); i++)
                        genAge?.Invoke(pawn, req);

                    if (!agePart.AllowPlayerStartingPawn(pawn, false, req))
                        SetRandomAgeInRange(pawn, agePart.allowedAgeRange);
                }

                if (pawn.gender != oldGender)
                {
                    if (!cachedName.TryGetValue((pawn.genes.Xenotype, pawn.gender), out var name))
                    {
                        pawn.Name = PawnBioAndNameGenerator.GeneratePawnName(
                            pawn, forcedLastName: req.FixedLastName, xenotype: xen);
                        cachedName[(pawn.genes.Xenotype, pawn.gender)] = pawn.Name;
                    }
                    else
                    {
                        pawn.Name = name;
                    }
                }

                if (!CheckGenderIsSatisfied(pawn))
                {
                    genderCount++;
                    return FinishOrContinueOnFailure();
                }

                if (agePart != null && !agePart.AllowPlayerStartingPawn(pawn, false, req))
                {
                    int bioYears = pawn.ageTracker.AgeBiologicalYears;
                    int chronoYears = pawn.ageTracker.AgeChronologicalYears;
                    Log.Warning(
                        $"[FasterRandomPlus][GenAgeWarning] Reroll #{randomRerollCounter}: " +
                        $"Generated age (biological={bioYears}y, chronological={chronoYears}y) " +
                        $"is outside the allowed range ({agePart.allowedAgeRange.min}-{agePart.allowedAgeRange.max}y). " +
                        $"Pawn={pawn.LabelShort}, Context={req.Context}");
                    ageCount++;
                    return FinishOrContinueOnFailure();
                }

                if (!IsAdult(pawn))
                {
                    pawn.story.Adulthood = null;
                }
                else
                {
                    if (pawn.story.GetBackstory(BackstorySlot.Adulthood) == null)
                    {
                        if (cachedAdultBs != null && cachedChildBs != null)
                        {
                            pawn.story.Childhood = cachedChildBs;
                            pawn.story.Adulthood = cachedAdultBs;
                        }
                        else
                        {
                            // PawnBioAndNameGenerator.GiveAppropriateBioAndNameTo(pawn, faction.def, req, xen);
                            SwapBackstoryWithShuffled(pawn, faction, req, xen);
                            noPositiveGainCount = 0;
                            if (pawn.story.GetBackstory(BackstorySlot.Adulthood) != null)
                            {
                                if (CheckBackstoryIsSatisfied(
                                        pawn.story.GetBackstory(BackstorySlot.Childhood),
                                        pawn.story.GetBackstory(BackstorySlot.Adulthood),
                                        requiredWorkTags))
                                {
                                    cachedChildBs = pawn.story.GetBackstory(BackstorySlot.Childhood);
                                    cachedAdultBs = pawn.story.GetBackstory(BackstorySlot.Adulthood);
                                }
                            }
                        }
                    }
                }

                swAge.Stop();
                totalAge += swAge.Elapsed.TotalMilliseconds;

                if (!CheckAgeIsSatisfied(pawn))
                {
                    ageCount++;
                    return FinishOrContinueOnFailure();
                }
                
                if (FasterRandomPlus.harInstalled && !BackstoriesFitPawn(pawn))
                {
                    SwapBackstoryWithShuffled(pawn, faction, req, xen);
                    tempChildBs = pawn.story.GetBackstory(BackstorySlot.Childhood);

                    if (!BackstoriesFitPawn(pawn)
                        || !CheckBackstoryIsSatisfied(tempChildBs,
                            pawn.story.GetBackstory(BackstorySlot.Adulthood), requiredWorkTags))
                        return FinishOrContinueOnFailure();
                }


                #endregion

                #region Trait

                swTraits.Restart();
                pawn.story.traits = new TraitSet(pawn);
                genTraits?.Invoke(pawn, req);
                foreach (var part in traitPart)
                    part.Notify_PawnGenerated(pawn, req.Context, false);
                swTraits.Stop();
                totalTraits += swTraits.Elapsed.TotalMilliseconds;

                if (!CheckTraitsIsSatisfied(pawn, requiredWorkTags))
                {
                    traitCount++;
                    return FinishOrContinueOnFailure();
                }

                #endregion

                #region Skill

                swSkills.Restart();
                pawn.skills = new Pawn_SkillTracker(pawn);
                genSkills?.Invoke(pawn, req);
                swSkills.Stop();
                totalSkills += swSkills.Elapsed.TotalMilliseconds;

                if (!CheckSkillsIsSatisfied(pawn))
                {
                    skillCount++;
                    skillRerollCount++;
                    if (skillRerollCount > 10)
                    {
                        // PawnBioAndNameGenerator.GiveAppropriateBioAndNameTo(pawn, faction.def, req, xen);
                        SwapBackstoryWithShuffled(pawn, faction, req, xen);
                        skillRerollCount = 0;
                        noPositiveGainCount = 0;
                        if (randomRerollCounter >= PawnFilter.RerollLimit)
                        {
                            endedByLimit = true;
                            return true;
                        }
                        return false;
                    }

                    var combinedDisabledTags = pawn.story.DisabledWorkTagsBackstoryAndTraits;

                    var blockedWorkTypes = DefDatabase<WorkTypeDef>.AllDefsListForReading
                        .Where(wt => (combinedDisabledTags & wt.workTags) != WorkTags.None)
                        .ToList();

                    var activeSkillFilters = pawnFilter.Skills
                        .Where(f =>
                            f.MinValue > PawnFilter.SkillMinDefault
                            || f.Passion != Passion.None);
                    bool bioFail = activeSkillFilters.Any(f => //백스토리가 스킬 필터를 방해할 경우 true
                    {
                        var rec = pawn.skills.skills.FirstOrDefault(r => r.def == f.SkillDef);
                        if (rec == null) return false;

                        bool disabled = rec.def.IsDisabled(combinedDisabledTags, blockedWorkTypes);

                        var childBs = pawn.story.GetBackstory(BackstorySlot.Childhood);
                        var adultBs = pawn.story.GetBackstory(BackstorySlot.Adulthood);
                        bool reducedByBackstory = adultBs == null ||
                                                  (childBs != null && childBs.skillGains.Any(sg =>
                                                      sg.skill == f.SkillDef && sg.amount < 0)) ||
                                                  adultBs.skillGains.Any(sg =>
                                                      sg.skill == f.SkillDef && sg.amount < 0);

                        return disabled || reducedByBackstory;
                    });

                    // if (randomRerollCounter > PawnFilter.RerollLimit - 10) 
                    // {
                    //     var childBs = pawn.story.GetBackstory(BackstorySlot.Childhood);
                    //     var adultBs = pawn.story.GetBackstory(BackstorySlot.Adulthood);
                    //     string childId = childBs != null ? childBs.title : "Nothing";
                    //     string adultId = adultBs  != null ? adultBs.title  : "Nothing";
                    //     StringBuilder debugLog = new StringBuilder();
                    //     debugLog.Append(
                    //         $"[{randomRerollCounter}] Backstory: Childhood={childId}, Adulthood={adultId}\n");
                    //     
                    //     var disabledTagsLog = pawn.story.DisabledWorkTagsBackstoryAndTraits;
                    //     debugLog.Append(
                    //         $"[{randomRerollCounter}] WorkTags: {disabledTagsLog}\n");
                    //     
                    //     var traits = pawn.story.traits.allTraits
                    //         .Select(t => t.def.defName)
                    //         .ToList();
                    //     var traitList = traits.Select(t => $"\"{t}\"").ToList();
                    //     debugLog.Append(
                    //         $"[{randomRerollCounter}] Traits: {string.Join(", ", traitList)}\n");
                    //     
                    //     var skillLevels = pawn.skills.skills
                    //         .Select(r => $"{r.def.defName}:{r.Level}")
                    //         .ToList();
                    //     var skillList = skillLevels.Select(t => $"\"{t}\"").ToList();
                    //     debugLog.Append(
                    //         $"[{randomRerollCounter}] Skill Levels: {string.Join(", ", skillList)}");
                    //     Log.Message(debugLog.ToString());
                    // }

                    if (bioFail)
                    {
                        bioFailCount++;
                        swRandomize.Restart();

                        bool backstoryConflictsWithSkillFilters =
                            activeSkillFilters.Any(f => //bioFail의 원인이 백스토리인지 확인하기 위한 플래그
                            {
                                var rec = pawn.skills.skills.FirstOrDefault(r => r.def == f.SkillDef);
                                if (rec == null) return false;
                                bool disabled = rec.def.IsDisabled(combinedDisabledTags, blockedWorkTypes);
                                var childBs = pawn.story.GetBackstory(BackstorySlot.Childhood);
                                var adultBs = pawn.story.GetBackstory(BackstorySlot.Adulthood);
                                bool negByBackstory =
                                    (childBs != null &&
                                     childBs.skillGains.Any(sg => sg.skill == f.SkillDef && sg.amount < 0))
                                    || (adultBs != null &&
                                        adultBs.skillGains.Any(sg => sg.skill == f.SkillDef && sg.amount < 0));
                                return disabled || negByBackstory;
                            });

                        if (backstoryConflictsWithSkillFilters)
                        {
                            //백스토리가 원인이면 셔플
                            SwapBackstoryWithShuffled(pawn, faction, req, xen);
                            var childBs = pawn.story.GetBackstory(BackstorySlot.Childhood);
                            var adultBs = pawn.story.GetBackstory(BackstorySlot.Adulthood);
                            if (CheckBackstoryIsSatisfied(childBs, adultBs, requiredWorkTags))
                            {
                                cachedChildBs = childBs;
                                cachedAdultBs = adultBs;
                            }

                            skillRerollCount = 0;
                            noPositiveGainCount = 0;
                        }

                        swRandomize.Stop();
                        totalRandomize += swRandomize.Elapsed.TotalMilliseconds;
                    }

                    bool noPositiveGainForAny =
                        activeSkillFilters.Any(f =>
                        {
                            var child = pawn.story.GetBackstory(BackstorySlot.Childhood);
                            var adult = pawn.story.GetBackstory(BackstorySlot.Adulthood);
                            bool pos =
                                (child?.skillGains.Any(g => g.skill == f.SkillDef && g.amount > 0) == true) ||
                                (adult?.skillGains.Any(g => g.skill == f.SkillDef && g.amount > 0) == true);
                            return !pos;
                        });

                    if (noPositiveGainForAny)
                        noPositiveGainCount++;

                    if (noPositiveGainCount >= 5)
                    {
                        // PawnBioAndNameGenerator.GiveAppropriateBioAndNameTo(pawn, faction.def, req, xen);
                        SwapBackstoryWithShuffled(pawn, faction, req, xen);

                        skillRerollCount = 0;
                        noPositiveGainCount = 0;
                        var newChildBs = pawn.story.GetBackstory(BackstorySlot.Childhood);
                        var newAdultBs = pawn.story.GetBackstory(BackstorySlot.Adulthood);
                        if (CheckBackstoryIsSatisfied(newChildBs, newAdultBs, requiredWorkTags))
                        {
                            cachedChildBs = newChildBs;
                            cachedAdultBs = newAdultBs;
                        }

                        // Log.Message("[FasterRandomPlus] 백스토리 스왑");
                    }

                    if (randomRerollCounter >= PawnFilter.RerollLimit)
                    {
                        endedByLimit = true;
                        return true;
                    }
                    return false;
                }

                #endregion

                #region Work

                swWork.Restart();
                pawn.workSettings?.EnableAndInitialize();
                swWork.Stop();
                totalWork += swWork.Elapsed.TotalMilliseconds;

                if (!CheckWorkIsSatisfied(pawn))
                {
                    workCount++;
                    return FinishOrContinueOnFailure();
                }

                #endregion

                #region Health

                swHealth.Restart();
                bool okHealth = false;
                int abilityCount = pawn.abilities.abilities.Count;
                for (int h = 0; h < 100 && !okHealth; h++)
                {
                    killed = false;
                    pawn.health.Reset();
                    if (pawn.abilities.abilities.Count > abilityCount)
                        pawn.abilities.abilities.RemoveRange(abilityCount, pawn.abilities.abilities.Count - abilityCount);
                    try
                    {
                        genHealth?.Invoke(pawn, req);
                        okHealth = !killed && !pawn.Dead && !pawn.Destroyed && (req.AllowDowned || !pawn.Downed);
                    }
                    catch
                    {
                    }
                }

                foreach (var part in hediffPart)
                    part.Notify_NewPawnGenerating(pawn, req.Context);

                swHealth.Stop();
                totalHealth += swHealth.Elapsed.TotalMilliseconds;

                //health
                if (!okHealth || killed || !CheckHealthIsSatisfied(pawn))
                {
                    healthCount++;
                    return FinishOrContinueOnFailure();
                }

                #endregion

                #region Passion

                passionCount++;
                swPassion.Restart();
                var disabledTags = pawn.story.DisabledWorkTagsBackstoryAndTraits;
                var disabledWorkTypes = DefDatabase<WorkTypeDef>.AllDefsListForReading
                    .Where(wt => (disabledTags & wt.workTags) != 0).ToList();
                var forcedPassionSkills =
                    new HashSet<SkillDef>(pawn.story.traits.allTraits.SelectMany(tr => tr.def.forcedPassions));

                foreach (var rec in pawn.skills.skills)
                {
                    if (pawn.story.traits.allTraits.Any(tr => tr.def.RequiresPassion(rec.def))
                        && rec.passion == Passion.None)
                    {
                        rec.passion = forcedPassionSkills.Contains(rec.def)
                            ? Passion.Major
                            : Passion.Minor;
                    }

                    if (rec.def.IsDisabled(disabledTags, disabledWorkTypes))
                    {
                        rec.passion = Passion.None;
                        rec.Level = 0;
                    }
                }

                swPassion.Stop();
                totalPassion += swPassion.Elapsed.TotalMilliseconds;
                
                #endregion
                

                #region Abilities

                swAbilities.Restart();
                abilitiesCount++;
                RefreshDirectAbilitiesFinal(pawn, req);
                swAbilities.Stop();
                totalAbilities += swAbilities.Elapsed.TotalMilliseconds;

                #endregion

                swGene.Restart();
                if (ModsConfig.BiotechActive)
                {
                    RebuildGenesClean(pawn, xen, req);
                }
                
                #region Gene

                swGene.Stop();
                totalGene += swGene.Elapsed.TotalMilliseconds;

                if (killed || !CheckPawnIsSatisfied(pawn))
                {
                    return FinishOrContinueOnFailure();
                }
                return true;

                #endregion

                // break;
            }
            catch (Exception ex)
            {
                Log.Warning(
                    $"[Faster RandomPlus] Error during reroll {randomRerollCounter}: {ex.Message}\n{ex.StackTrace}");
            }

            // randomRerollCounter++;
            return FinishOrContinueOnFailure();
        }
        
        public static void AbortReroll()
        {
            // 취소
        }
        
        public static void EndReroll()
        {
            
            if (endedByLimit)
            {
                swVanilla.Restart();
                bool oldFlag = FasterRandomPlus.isRerolling;
                

                try
                {
                    FasterRandomPlus.isRerolling = false;

                    RandomSettings.randomRerollCounter =
                        Math.Max(randomRerollCounter, RandomSettings.PawnFilter.RerollLimit);

                    FasterRandomPlus.runVanillaRerollOnce = true;

                    RandomSettings.Reroll(RerollJob.PawnIndex);

                    randomRerollCounter = RandomSettings.randomRerollCounter;
                }
                finally
                {
                    FasterRandomPlus.runVanillaRerollOnce = false;
                    FasterRandomPlus.isRerolling = oldFlag;

                    swVanilla.Stop();
                    vanilla += swVanilla.Elapsed.TotalMilliseconds;
                }
            }
            else
            {
                bool Mismatch(Gender g, BodyTypeDef bt)
                    => (g == Gender.Male && bt == BodyTypeDefOf.Female)
                       || (g == Gender.Female && bt == BodyTypeDefOf.Male);

                finalCount++;

                swFinalNotify.Restart();
                foreach (var part in Find.Scenario.AllParts)
                    if (!(part is ScenPart_ForcedHediff))
                        part.Notify_NewPawnGenerating(pawn, req.Context);
                swFinalNotify.Stop();
                totalFinalNotify += swFinalNotify.Elapsed.TotalMilliseconds;

                swRelations.Restart();
                if (!req.AllowedDevelopmentalStages.Newborn() && req.CanGeneratePawnRelations)
                {
                    bool oldFlag = FasterRandomPlus.isRerolling;

                    try
                    {
                        FasterRandomPlus.isRerolling = false;
                        MiGeneratePawnRelations.Invoke(null, new object[] { pawn, req });
                    }
                    finally
                    {
                        FasterRandomPlus.isRerolling = oldFlag;
                    }
                }

                swRelations.Stop();
                totalRelations += swRelations.Elapsed.TotalMilliseconds;

                swStyle.Restart();
                genBodyType?.Invoke(pawn, req);
                if (Mismatch(pawn.gender, pawn.story.bodyType))
                {
                    var savedAdult = pawn.story.Adulthood;
                    pawn.story.Adulthood = null;
                    var fallback = PawnGenerator.GetBodyTypeFor(pawn);
                    pawn.story.Adulthood = savedAdult;

                    pawn.story.bodyType = fallback
                                          ?? (pawn.gender == Gender.Female
                                              ? BodyTypeDefOf.Female
                                              : BodyTypeDefOf.Male);
                }

                FixHeadGender(pawn);
                GeneratePawnStyle(pawn);
                swStyle.Stop();
                totalStyle += swStyle.Elapsed.TotalMilliseconds;

                swRedress.Restart();
                InvalidateApparelRequirements(pawn);
                var oldHediffs = new HashSet<Hediff>(pawn.health.hediffSet.hediffs);
                PawnGenerator.RedressPawn(pawn, req);
                foreach (var h in pawn.health.hediffSet.hediffs
                             .Where(h => h.def == HediffDefOf.Scarification && !oldHediffs.Contains(h)).ToList())
                    pawn.health.RemoveHediff(h);
                swRedress.Stop();
                totalRedress += swRedress.Elapsed.TotalMilliseconds;

                // if (ModsConfig.AnomalyActive && preserveForcedMutant && forcedMutant != null)
                // {
                //     if (!pawn.IsMutant || pawn.mutant == null || pawn.mutant.Def != forcedMutant)
                //     {
                //         MutantUtility.SetFreshPawnAsMutant(pawn, forcedMutant);
                //     }
                // }

                StartingPawnUtility.GeneratePossessions(pawn);

                swFinalNotify.Restart();
                foreach (var part in Find.Scenario.AllParts)
                    if (!(part is ScenPart_ForcedTrait))
                        part.Notify_PawnGenerated(pawn, req.Context, true);
                swFinalNotify.Stop();
                totalFinalNotify += swFinalNotify.Elapsed.TotalMilliseconds;
            }
            
            swTotal.Stop();
            totalOverall += swTotal.Elapsed.TotalMilliseconds;
            countRuns++;

            //Debug Logging
            // Log.Message(
            //     $"[FasterRandomPlus] Reroll Complete #{randomRerollCounter}\n" +
            //     $"First: {swFirst.Elapsed.TotalMilliseconds:F1} ms," +
            //     $"Backstory Caching({cacheCount1}, {cacheCount2}): {swCaching.Elapsed.TotalMilliseconds:F1} ms,\n" +
            //     $"Gender({genderCount}): {totalGender:F1} ms, " +
            //     $"Age({ageCount}): {totalAge:F1} ms, " +
            //     $"Traits({traitCount}): {totalTraits:F1} ms, " +
            //     $"Skills({skillCount}): {totalSkills:F1} ms,\n" +
            //     $"Health({healthCount}): {totalHealth:F1} ms, " +
            //     $"Health({abilitiesCount}): {totalAbilities:F1} ms, " +
            //     $"Gene: {totalGene:F1} ms,\n" +
            //     $"Work({workCount}): {totalWork:F1} ms, " +
            //     $"passion({passionCount}): {totalPassion:F1} ms, " +
            //     $"style: {totalStyle:F1} ms, " +
            //     $"finalNotify({finalCount}): {totalFinalNotify:F1} ms,\n" +
            //     $"Redress: {totalRedress:F1} ms, " +
            //     $"Relations: {totalRelations:F1} ms, " +
            //     $"Randomize: {totalRandomize:F1} ms, " +
            //     $"Overall: {totalOverall:F1} ms,\n" +
            //     $"vanilla: {vanilla:F1} ms,\n" +
            //     $"BioFailCount: {bioFailCount}, " +
            //     $"RerollCount: {randomRerollCounter}"
            // );
            totalAge = totalTraits = totalSkills =
                totalHealth = totalAbilities = totalGene = totalGender =
                    totalWork = totalPassion = totalStyle = totalFinalNotify =
                        totalRedress = totalRelations = totalRandomize = totalOverall = 
                            vanilla = 0;
        }


        public static void ResetRerollCounter() => randomRerollCounter = 0;

        public static void ClearCache()
        {
            cachedName?.Clear();
            cachedName = null;
            cachedChildBs = null;
            cachedAdultBs = null;
            // forcedMutant = null;
            // preserveForcedMutant = false;

            pawn = null;
            pawns = null;
            faction = null;
            xen = null;
            agePart = null;
            traitPart = null;
            hediffPart = null;
        }

        static WorkTags RequiredTagsFromSkill(SkillDef skill)
        {
            WorkTags common = WorkTags.None;
            bool found = false;

            foreach (var w in DefDatabase<WorkTypeDef>.AllDefsListForReading)
            {
                if (w.relevantSkills == null || !w.relevantSkills.Contains(skill)) continue;
                common = found ? common & w.workTags : w.workTags;
                found = true;
            }

            if (skill.neverDisabledBasedOnWorkTypes) common = WorkTags.None;
            return common | skill.disablingWorkTags;
        }

        private static void SetRandomAgeInRange(Pawn pawn, IntRange ageRangeYears)
        {
            long minTicks = (long)ageRangeYears.min * GenDate.TicksPerYear;
            long maxTicks = (long)ageRangeYears.max * GenDate.TicksPerYear;

            long randomTicks = (long)Rand.Range(minTicks, maxTicks);

            pawn.ageTracker.AgeBiologicalTicks = randomTicks;
            pawn.ageTracker.AgeChronologicalTicks = randomTicks;
        }

        private static bool CheckBackstoryIsSatisfied(BackstoryDef childBs, BackstoryDef adultBs, WorkTags req)
        {
            WorkTags disabled =
                (childBs?.workDisables ?? WorkTags.None) |
                (adultBs?.workDisables ?? WorkTags.None);

            if (FasterRandomPlus.harInstalled)
            {
                disabled |= GetHARForcedTraitDisabledWorkTags(childBs);
                disabled |= GetHARForcedTraitDisabledWorkTags(adultBs);
            }

            if ((req & disabled) != WorkTags.None)
                return false;
            
            if (!skipTraitBlockCheck && !Page_RandomEditor.MOD_WELL_MET
                                     && (BlocksTraitFilter(childBs) || BlocksTraitFilter(adultBs)))
                return false;

            switch (PawnFilter.FilterIncapable)
            {
                case PawnFilter.IncapableOptions.NoDumbLabor:
                    return (disabled & WorkTags.ManualDumb) == WorkTags.None;
                case PawnFilter.IncapableOptions.AllowNone:
                    return disabled == WorkTags.None;
                case PawnFilter.IncapableOptions.AllowAll:
                default:
                    return true;
            }
        }
        
        // 백스토리가 특성 필터를 통과할 수 없으면 true
        private static bool BlocksTraitFilter(BackstoryDef bs)
        {
            if (bs == null) return false;

            var kind = pawn.kindDef;
            if (!kind.fixedChildBackstories.NullOrEmpty() || !kind.fixedAdultBackstories.NullOrEmpty())
                return false;

            bool grantedElsewhere = (traitPart != null && traitPart.Length > 0)
                                    || !kind.forcedTraits.NullOrEmpty();

            foreach (var tc in pawnFilter.Traits)
            {
                var trait = tc?.trait;
                if (trait?.def == null) continue;

                if (tc.traitFilter == TraitContainer.TraitFilterType.Required
                    && !grantedElsewhere && bs.DisallowsTrait(trait.def, trait.Degree))
                    return true;
                
                if (tc.traitFilter == TraitContainer.TraitFilterType.Required
                    && !grantedElsewhere && bs.forcedTraits != null)
                    foreach (var forced in bs.forcedTraits)
                        if (forced.def != null && (forced.def == trait.def
                                ? forced.degree != trait.Degree
                                : trait.def.ConflictsWith(forced.def)))
                            return true;
                
                if (tc.traitFilter == TraitContainer.TraitFilterType.Excluded
                    && FasterRandomPlus.harInstalled && HarAlwaysForcesTrait(bs, trait))
                    return true;

                if (tc.traitFilter == TraitContainer.TraitFilterType.Excluded && bs.forcedTraits != null)
                    foreach (var forced in bs.forcedTraits)
                        if (forced.def == trait.def && forced.degree == trait.Degree)
                            return true;
            }

            return false;
        }

        // HAR 백스토리가 항상 주는 특성이면 true
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool HarAlwaysForcesTrait(BackstoryDef bs, Trait trait)
        {
            if (!(bs is AlienBackstoryDef alien) || alien.forcedTraitsChance == null) return false;

            foreach (var e in alien.forcedTraitsChance)
            {
                if (e.chance < 100f || e.commonalityMale >= 0f || e.commonalityFemale >= 0f) continue;

                if (e.entry?.def == trait.def && e.entry.degree == trait.Degree) return true;

                if (e.options == null || e.options.Count > e.count) continue;

                foreach (var o in e.options)
                    if (o.chance >= 100f && o.commonalityMale < 0f && o.commonalityFemale < 0f
                        && o.entry?.def == trait.def && o.entry.degree == trait.Degree)
                        return true;
            }

            return false;
        }
        
        // HAR 백스토리의 나이 제한과 성별 전용 조건에 맞으면 true
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool BackstoriesFitPawn(Pawn pawn)
        {
            if (!pawn.kindDef.fixedChildBackstories.NullOrEmpty() || !pawn.kindDef.fixedAdultBackstories.NullOrEmpty())
                return true;

            int bioAge = pawn.ageTracker.AgeBiologicalYears;
            int chronoAge = pawn.ageTracker.AgeChronologicalYears;

            for (int i = 0; i < 2; i++)
            {
                var bs = (i == 0 ? pawn.story.Childhood : pawn.story.Adulthood) as AlienBackstoryDef;
                if (bs == null) continue;

                if ((pawn.gender == Gender.Female ? bs.femaleCommonality : bs.maleCommonality) <= 0f) return false;
                if (bs.bioAgeRange != default(IntRange)
                    && (bioAge <= bs.bioAgeRange.min || bioAge >= bs.bioAgeRange.max)) return false;
                if (bs.chronoAgeRange != default(IntRange)
                    && (chronoAge <= bs.chronoAgeRange.min || chronoAge >= bs.chronoAgeRange.max)) return false;
            }

            return true;
        }
        
        private static WorkTags GetHARForcedTraitDisabledWorkTags(BackstoryDef backstory)
        {
            if (!(backstory is AlienBackstoryDef alienBackstory))
                return WorkTags.None;

            WorkTags disabled = WorkTags.None;

            foreach (var entry in alienBackstory.forcedTraitsChance)
            {
                if (entry.chance < 100f)
                    continue;

                if (entry.entry?.def == null)
                    continue;

                disabled |= entry.entry.def.disabledWorkTags;
            }

            return disabled;
        }

        private static bool CheckPawnIsSatisfied(Pawn pawn)
        {
            return CheckGenderIsSatisfied(pawn)
                   && CheckSkillsIsSatisfied(pawn)
                   && CheckTraitsIsSatisfied(pawn, WorkTags.None)
                   && CheckHealthIsSatisfied(pawn)
                   && CheckWorkIsSatisfied(pawn)
                   && CheckAgeIsSatisfied(pawn);
        }
        
        private static bool FinishOrContinueOnFailure()
        {
            // skillRerollCount = 0;

            if (randomRerollCounter >= PawnFilter.RerollLimit)
            {
                endedByLimit = true;
                return true;
            }

            endedByLimit = false;
            return false;
        }

        private static bool CheckAgeIsSatisfied(Pawn pawn)
        {
            var r = pawnFilter.ageRange;
            long age = pawn.ageTracker.AgeBiologicalYears;
            return (r.min == PawnFilter.MinAgeDefault && r.max == PawnFilter.MaxAgeDefault)
                   || (r.min <= age && (r.max == PawnFilter.MaxAgeDefault || r.max >= age));
        }

        private static bool CheckGenderIsSatisfied(Pawn pawn)
        {
            return pawnFilter.Gender == Gender.None
                   || pawn.gender == Gender.None
                   || pawn.gender == pawnFilter.Gender;
        }

        private static bool CheckSkillsIsSatisfied(Pawn pawn)
        {
            var recs = pawn.skills.skills;
            foreach (var f in pawnFilter.Skills)
            {
                if (f.Passion != Passion.None || f.MinValue > 0)
                {
                    var rec = recs.FirstOrDefault(r => r.def == f.SkillDef);
                    if (rec == null) return false;
                    var effPassion = GetEffectivePassion(pawn, rec);
                    if (effPassion < f.Passion || rec.Level < f.MinValue)
                        return false;
                }
            }

            int passionCount = recs.Count(r => GetEffectivePassion(pawn, r) > Passion.None);

            var pr = pawnFilter.passionRange;
            if (pr.min > PawnFilter.PassionMinDefault || pr.max < PawnFilter.PassionMaxDefault)
            {
                if (passionCount < pr.min || passionCount > pr.max) return false;
            }

            var sr = pawnFilter.skillRange;
            if (sr.min != PawnFilter.SkillMinDefault || sr.max != PawnFilter.SkillMaxDefault)
            {
                int total = 0;
                for (int i = 0; i < recs.Count; i++)
                {
                    if (pawnFilter.countOnlyHighestAttack && i == 0)
                    {
                        total += Math.Max(recs[0].Level, recs[1].Level);
                        i = 1;
                    }
                    else if (!pawnFilter.countOnlyPassion || GetEffectivePassion(pawn, recs[i]) > Passion.None)
                    {
                        total += recs[i].Level;
                    }
                }

                if (total < sr.min || total > sr.max) return false;
            }

            return true;
        }

        private static Passion GetEffectivePassion(Pawn pawn, SkillRecord rec)
        {
            if ((pawn.story.DisabledWorkTagsBackstoryAndTraits & rec.def.disablingWorkTags) != 0)
                return Passion.None;
            return rec.passion;
        }

        private static bool CheckTraitsIsSatisfied(Pawn pawn, WorkTags req)
        {
            if (Page_RandomEditor.MOD_WELL_MET) return true;

            if ((pawn.story.DisabledWorkTagsBackstoryAndTraits & req) != WorkTags.None) return false;
            
            foreach (var tc in pawnFilter.Traits)
            {
                bool has = HasTrait(pawn, tc.trait);
                if (tc.traitFilter == TraitContainer.TraitFilterType.Required && !has) return false;
                if (tc.traitFilter == TraitContainer.TraitFilterType.Excluded && has) return false;
            }

            if (pawnFilter.RequiredTraitsInPool > 0 && pawnFilter.RequiredTraitsInPool <= pawnFilter.Traits.Count())
            {
                int count = 0;
                foreach (var tc in pawnFilter.Traits)
                    if (tc.traitFilter == TraitContainer.TraitFilterType.Optional && HasTrait(pawn, tc.trait))
                    {
                        if (++count >= pawnFilter.RequiredTraitsInPool) break;
                    }

                if (count < pawnFilter.RequiredTraitsInPool) return false;
            }

            return true;
        }
        
        private static bool IsHiddenHealth(Hediff hd)
        {
            return !hd.Visible;
        }

        // 종족이나 백스토리가 무조건 주는 상태면 true
        private static bool IsForcedHealth(Hediff hd)
        {
            var kind = hd.pawn?.kindDef;
            if (kind == null) return false;

            if (forcedHealthKind != kind)
            {
                forcedHealth.Clear();

                if (kind.startingHediffs != null)
                    foreach (var sh in kind.startingHediffs)
                        if ((sh.chance ?? 1f) >= 1f)
                            forcedHealth.Add(sh.def);

                if (kind.techHediffsRequired != null)
                    foreach (var part in kind.techHediffsRequired)
                    {
                        var implant = part.GetCompProperties<CompProperties_UseEffectInstallImplant>();
                        if (implant?.hediffDef != null) forcedHealth.Add(implant.hediffDef);

                        foreach (var recipe in DefDatabase<RecipeDef>.AllDefsListForReading)
                            if (recipe.addsHediff != null && recipe.IsIngredient(part))
                                forcedHealth.Add(recipe.addsHediff);
                    }

                forcedHealthKind = kind;
            }

            return forcedHealth.Contains(hd.def)
                   || (FasterRandomPlus.harInstalled && IsHarBackstoryHealth(hd));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsHarBackstoryHealth(Hediff hd)
        {
            var story = hd.pawn.story;
            return story != null
                   && ((story.Childhood is AlienBackstoryDef child && child.forcedHediffs?.Contains(hd.def) == true)
                       || (story.Adulthood is AlienBackstoryDef adult && adult.forcedHediffs?.Contains(hd.def) == true));
        }

        private static bool IsGeneAffectedHealth(Hediff hd)
        {
            return ModsConfig.BiotechActive
                   && hd is Hediff_ChemicalDependency cd
                   && cd.LinkedGene != null;
        }

        private static bool CheckHealthIsSatisfied(Pawn pawn)
        {
            switch (pawnFilter.FilterHealthCondition)
            {
                case PawnFilter.HealthOptions.OnlyStartCondition:
                    foreach (var hd in pawn.health.hediffSet.hediffs)
                        if (hd.def.defName != "CryptosleepSickness"
                            && hd.def.defName != "Malnutrition"
                            && !IsGeneAffectedHealth(hd) 
                            && !IsHiddenHealth(hd))
                            return false;
                    break;
                case PawnFilter.HealthOptions.NoPain:
                    foreach (var hd in pawn.health.hediffSet.hediffs)
                        if (hd.PainOffset > 0 && !IsGeneAffectedHealth(hd))
                            return false;
                    break;
                case PawnFilter.HealthOptions.NoAddiction:
                    foreach (var hd in pawn.health.hediffSet.hediffs)
                        if (hd is Hediff_Addiction && !IsGeneAffectedHealth(hd))
                            return false;
                    break;
                case ForcedHealthOnly:
                    foreach (var hd in pawn.health.hediffSet.hediffs)
                        if (!IsGeneAffectedHealth(hd) && !IsHiddenHealth(hd) && !IsForcedHealth(hd))
                            return false;
                    break;
                case PawnFilter.HealthOptions.AllowNone:
                    foreach (var hd in pawn.health.hediffSet.hediffs)
                        if (!IsGeneAffectedHealth(hd) && !IsHiddenHealth(hd))
                            return false;

                    break;
            }

            return true;
        }

        private static bool CheckWorkIsSatisfied(Pawn pawn)
        {
            switch (pawnFilter.FilterIncapable)
            {
                case PawnFilter.IncapableOptions.NoDumbLabor:
                    if ((pawn.story.DisabledWorkTagsBackstoryAndTraits & WorkTags.ManualDumb) == WorkTags.ManualDumb)
                        return false;
                    break;
                case PawnFilter.IncapableOptions.AllowNone:
                    if (pawn.story.DisabledWorkTagsBackstoryAndTraits != WorkTags.None)
                        return false;
                    break;
            }

            return true;
        }

        private static bool HasTrait(Pawn pawn, Trait trait)
        {
            foreach (var t in pawn.story.traits.allTraits)
                if ((t == null && trait == null) || (t != null && trait != null && t.Label == trait.Label))
                    return true;
            return false;
        }
        
        private static void RefreshDirectAbilitiesFinal(Pawn pawn, PawnGenerationRequest req)
        {
            if (pawn == null) return;

            if (pawn.abilities == null)
                pawn.abilities = new Pawn_AbilityTracker(pawn);

            if (req.KindDef?.abilities != null)
            {
                foreach (var ability in req.KindDef.abilities)
                {
                    if (ability != null)
                        pawn.abilities.GainAbility(ability);
                }
            }

            if (FasterRandomPlus.harInstalled)
                RegrantHarRaceAbilities(pawn);
            
            foreach (var hediff in pawn.health.hediffSet.hediffs)
            {
                var comps = hediff.def.comps;
                if (comps == null) continue;

                foreach (var comp in comps)
                {
                    if (!(comp is HediffCompProperties_GiveAbility giveAbility) ||
                        comp.compClass != typeof(HediffComp_GiveAbility))
                        continue;

                    if (giveAbility.abilityDef != null)
                        pawn.abilities.GainAbility(giveAbility.abilityDef);

                    if (giveAbility.abilityDefs == null) continue;

                    foreach (var ability in giveAbility.abilityDefs)
                    {
                        if (ability != null)
                            pawn.abilities.GainAbility(ability);
                    }
                }
            }

            // RaceFix.Apply(pawn);

            pawn.abilities.Notify_TemporaryAbilitiesChanged();
        }

        private static void RegrantHarRaceAbilities(Pawn pawn)
        {
            var race = pawn?.def as ThingDef_AlienRace;

            var entries = race?.alienRace?.generalSettings?.abilities;
            if (entries == null) return;

            foreach (var entry in entries)
            {
                if (entry == null) continue;

                foreach (var ability in entry.Select(pawn))
                {
                    if (ability != null)
                        pawn.abilities.GainAbility(ability);
                }
            }
        }
        
        private static void FixHeadGender(Pawn pawn)
        {
            var head = pawn.story.headType;
            if (head == null || (head.gender != Gender.None && head.gender != pawn.gender))
                PickRandomHead(pawn);
        }

        private static void PickRandomHead(Pawn pawn)
        {
            var old = pawn.story.headType;
            IEnumerable<HeadTypeDef> heads = DefDatabase<HeadTypeDef>.AllDefsListForReading;
            if (FasterRandomPlus.harInstalled) heads = FilterHarHeads(heads, pawn);

            if (!pawn.story.TryGetRandomHeadFromSet(heads.Where(x => x.randomChosen)))
                pawn.story.headType = old;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IEnumerable<HeadTypeDef> FilterHarHeads(IEnumerable<HeadTypeDef> heads, Pawn pawn)
            => HarmonyPatches.HeadTypeFilter(heads, pawn);

        private static void GeneratePawnStyle(Pawn pawn)
        {
            if (!pawn.RaceProps.Humanlike) return;
            try
            {
                pawn.story.hairDef = PawnStyleItemChooser.RandomHairFor(pawn);
                if (pawn.style == null) return;
                pawn.style.beardDef = (pawn.gender == Gender.Male)
                    ? PawnStyleItemChooser.RandomBeardFor(pawn)
                    : BeardDefOf.NoBeard;
                if (ModsConfig.IdeologyActive)
                {
                    pawn.style.FaceTattoo = PawnStyleItemChooser.RandomTattooFor(pawn, TattooType.Face);
                    pawn.style.BodyTattoo = PawnStyleItemChooser.RandomTattooFor(pawn, TattooType.Body);
                }
                else pawn.style.SetupTattoos_NoIdeology();
            }
            catch
            {
            }
        }
        
        static List<BackstoryCategoryFilter> BuildBackstoryFilters(Pawn pawn, FactionDef factionDef)
        {
            if (pawn.DevelopmentalStage.Baby())
                return new List<BackstoryCategoryFilter> { FRP_NewbornCategoryGroup };

            if (pawn.DevelopmentalStage.Child())
            {
                if (factionDef == FactionDefOf.PlayerTribe)
                    return LifeStageWorker_HumanlikeChild.ChildTribalBackstoryFilters;
                return new List<BackstoryCategoryFilter> { PawnBioAndNameGenerator.ChildCategoryGroup };
            }

            if (!pawn.kindDef.backstoryFiltersOverride.NullOrEmpty())
                return pawn.kindDef.backstoryFiltersOverride;

            var list = new List<BackstoryCategoryFilter>();
            if (!pawn.kindDef.backstoryFilters.NullOrEmpty())
                list.AddRange(pawn.kindDef.backstoryFilters);
            if (!factionDef?.backstoryFilters.NullOrEmpty() ?? false)
                foreach (var b in factionDef.backstoryFilters)
                    if (!list.Contains(b)) list.Add(b);

            if (list.Count == 0)
                list.Add(FRP_FallbackCategoryGroup);

            return list;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static List<BackstoryCategoryFilter> ApplyHarIfAny(List<BackstoryCategoryFilter> filters, Pawn pawn)
        {
            var defType = pawn.def?.GetType();
            bool isAlienRace = defType != null && defType.FullName == "AlienRace.ThingDef_AlienRace";
            if (isAlienRace && pawn.DevelopmentalStage.Juvenile())
            {
                int index = pawn.DevelopmentalStage.Baby()
                    ? 3
                    : 0; // 0=Child, 3=Newborn
                return HarmonyPatches.LifeStageStartedHelper(filters, pawn, index);
            }

            return filters;
        }
        
        public static bool IsAdult(Pawn pawn)
        {
            float minAdult = (float)MinAgeForAdulthood.GetValue(null);

            if (FasterRandomPlus.harInstalled && MiGetMinAgeForAdulthood != null)
                minAdult = (float)MiGetMinAgeForAdulthood.Invoke(null, new object[] { pawn, minAdult });

            return pawn.ageTracker.AgeBiologicalYearsFloat >= minAdult;
        }

        //PawnBioAndNameGenerator.GiveAppropriateBioAndNameTo()를 대체
        static void SwapBackstoryWithShuffled(Pawn pawn, Faction faction, PawnGenerationRequest req, XenotypeDef xen)
        {
            var filters = BuildBackstoryFilters(pawn, faction?.def);
            if (FasterRandomPlus.harInstalled) filters = ApplyHarIfAny(filters, pawn);

            bool isAdult = IsAdult(pawn);
            var fixedChild = pawn.kindDef.fixedChildBackstories;
            var fixedAdult = pawn.kindDef.fixedAdultBackstories;

            if (!fixedChild.NullOrEmpty())
                pawn.story.Childhood = fixedChild.RandomElement();
            else
                PawnBioAndNameGenerator.FillBackstorySlotShuffled(
                    pawn, BackstorySlot.Childhood, filters, faction.def,
                    isAdult ? BackstorySlot.Adulthood : (BackstorySlot?)null);

            if (!isAdult) return;

            if (!fixedAdult.NullOrEmpty())
                pawn.story.Adulthood = fixedAdult.RandomElement();
            else
                PawnBioAndNameGenerator.FillBackstorySlotShuffled(
                    pawn, BackstorySlot.Adulthood, filters, faction.def);
        
        }
        
        // 일부 모드 호환성 때문에 제거(PostRemove)
        // public static void RemoveAllGenesWithSideEffects(Pawn pawn)
        // {
        //     if (!ModsConfig.BiotechActive || pawn?.genes == null) return;
        //
        //     var genes = pawn.genes.GenesListForReading.ToList();
        //     for (int i = genes.Count - 1; i >= 0; i--)
        //     {
        //         try
        //         {
        //             pawn.genes.RemoveGene(genes[i]);
        //         }
        //         catch (Exception ex)
        //         {
        //             Log.Warning($"[FasterRandomPlus] Failed to remove gene {genes[i]?.def?.defName}: {ex.Message}");
        //         }
        //     }
        // }

        private static void RebuildGenesClean(Pawn pawn, XenotypeDef xenotype, PawnGenerationRequest req)
        {
            if (!ModsConfig.BiotechActive || pawn == null) return;

            // RemoveAllGenesWithSideEffects(pawn);
            
            pawn.genes = new Pawn_GeneTracker(pawn);
            
            pawn.story.furDef = null;
            pawn.story.skinColorOverride = pawn.kindDef.skinColorOverride;
            PickRandomHead(pawn);

            genGenes?.Invoke(pawn, xenotype, req);

            pawn.story?.traits?.RecalculateSuppression();
            pawn.skills?.DirtyAptitudes();
            pawn.Notify_DisabledWorkTypesChanged();
            pawn.Drawer?.renderer?.SetAllGraphicsDirty();
        }

        private static void InvalidateApparelRequirements(Pawn pawn)
        {
            if (pawn?.apparel == null) return;

            pawn.apparel.Notify_IdeoChanged();
            pawn.apparel.Notify_RoleChanged();
            pawn.apparel.Notify_TitleChanged();
        }
    }
}