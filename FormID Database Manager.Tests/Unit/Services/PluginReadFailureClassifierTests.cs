#nullable enable

using System;
using System.IO;
using System.Reflection;
using FormID_Database_Manager.Services;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace FormID_Database_Manager.Tests.Unit.Services;

/// <summary>
///     Exhaustively tests the single behind-the-seam Plugin-read failure classifier across every ADR-0016 rule without
///     any Moq proxies: nested-cancellation unwrapping, Unresolvable Master chain search, all Plugin-data families,
///     Mutagen enrichment wrapper look-through, unlisted causes, cause-message precedence, blank-message fallback,
///     phase preservation, and argument guards.
/// </summary>
public sealed class PluginReadFailureClassifierTests
{
    private const string PluginName = "Tested.esp";

    /// <summary>
    ///     Distinct wording carried by test-built enrichment wrappers so assertions prove the classified cause's
    ///     message was reported instead of the wrapper's.
    /// </summary>
    private const string WrapperWording = "Wrapper wording.";

    /// <summary>
    ///     Every Plugin-data failure family: the eight families on the list plus the bare <see cref="RecordException" />
    ///     Mutagen raises with no inner cause (ADR-0016 rules 2 and 3).
    /// </summary>
    private static readonly string[] PluginDataFailureFamilyNames =
    [
        nameof(MalformedDataException),
        nameof(RecordException),
        nameof(ArgumentException),
        nameof(OverflowException),
        nameof(IOException),
        nameof(UnauthorizedAccessException),
        nameof(InvalidDataException),
        nameof(IndexOutOfRangeException),
        nameof(RecordCollisionException)
    ];

    /// <summary>
    ///     Mutagen's three enrichment wrappers, which the classifier looks through to the underlying cause.
    /// </summary>
    private static readonly string[] EnrichmentWrapperNames =
    [
        nameof(RecordException),
        nameof(SubrecordException),
        nameof(ModGroupsMalformedException)
    ];

    /// <summary>
    ///     Wrappers a master-resolution failure can sit behind: each enrichment wrapper, a listed Plugin-data cause,
    ///     and an exception the application does not recognise.
    /// </summary>
    private static readonly string[] MasterFailureWrapperNames =
    [
        nameof(RecordException),
        nameof(SubrecordException),
        nameof(ModGroupsMalformedException),
        nameof(IOException),
        nameof(InvalidOperationException)
    ];

    private static readonly string[] DefinedPhaseNames =
    [
        nameof(PluginReadPhase.OpeningPlugin),
        nameof(PluginReadPhase.ReadingRecords)
    ];

    public static TheoryData<string> PluginDataFailureFamilies => [.. PluginDataFailureFamilyNames];

    public static TheoryData<string> EnrichmentWrappers => [.. EnrichmentWrapperNames];

    public static TheoryData<string> MasterFailureWrappers => [.. MasterFailureWrapperNames];

    public static TheoryData<string> Phases => [.. DefinedPhaseNames];

    public static TheoryData<string, string> PluginDataFailureFamiliesPerPhase
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var family in PluginDataFailureFamilyNames)
            {
                foreach (var phaseName in DefinedPhaseNames)
                {
                    data.Add(family, phaseName);
                }
            }

            return data;
        }
    }

    public static TheoryData<string, string> PluginDataFailureFamiliesBehindEachEnrichmentWrapper
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var family in PluginDataFailureFamilyNames)
            {
                foreach (var wrapper in EnrichmentWrapperNames)
                {
                    data.Add(family, wrapper);
                }
            }

            return data;
        }
    }

    public static TheoryData<string, string> EnrichmentWrappersPerPhase
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var wrapper in EnrichmentWrapperNames)
            {
                foreach (var phaseName in DefinedPhaseNames)
                {
                    data.Add(wrapper, phaseName);
                }
            }

            return data;
        }
    }

    public static TheoryData<string, string> MasterFailureWrappersPerPhase
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var wrapper in MasterFailureWrapperNames)
            {
                foreach (var phaseName in DefinedPhaseNames)
                {
                    data.Add(wrapper, phaseName);
                }
            }

            return data;
        }
    }

    public static TheoryData<string> CancellationWrappers =>
    [
        nameof(RecordException),
        nameof(SubrecordException),
        nameof(ModGroupsMalformedException),
        nameof(IOException),
        nameof(InvalidOperationException),
        nameof(TargetInvocationException),
        nameof(MissingModException)
    ];

    // ---------------------------------------------------------------------------------------------------------
    // Nested-cancellation unwrapping (absorbed from NestedCancellationTests).
    // ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void RethrowIfCancellationPresent_NullException_ThrowsArgumentNullException()
    {
        var exception = Assert.Throws<ArgumentNullException>(() =>
            PluginReadFailureClassifier.RethrowIfCancellationPresent(null!));

        Assert.Equal("exception", exception.ParamName);
    }

    [Fact]
    public void RethrowIfCancellationPresent_ExceptionIsItselfCancellation_ThrowsThatCancellation()
    {
        var cancellation = new OperationCanceledException("Plugin read cancelled.");

        var thrown = Assert.Throws<OperationCanceledException>(() =>
            PluginReadFailureClassifier.RethrowIfCancellationPresent(cancellation));

        Assert.Same(cancellation, thrown);
    }

    [Fact]
    public void RethrowIfCancellationPresent_CancellationInsideAMutagenRecordException_ThrowsTheOriginalCancellation()
    {
        var cancellation = new OperationCanceledException("Record read cancelled.");
        var wrapper = new RecordException(
            formKey: null,
            recordType: null,
            modKey: ModKey.FromNameAndExtension("Cancelled.esp"),
            edid: null,
            innerException: cancellation);

        var thrown = Assert.Throws<OperationCanceledException>(() =>
            PluginReadFailureClassifier.RethrowIfCancellationPresent(wrapper));

        Assert.Same(cancellation, thrown);
    }

    [Fact]
    public void RethrowIfCancellationPresent_CancellationSeveralWrappersDeep_ThrowsTheOriginalCancellation()
    {
        var cancellation = new OperationCanceledException("Getter cancelled.");
        var wrapper = new InvalidOperationException(
            "outer",
            new TargetInvocationException(cancellation));

        var thrown = Assert.Throws<OperationCanceledException>(() =>
            PluginReadFailureClassifier.RethrowIfCancellationPresent(wrapper));

        Assert.Same(cancellation, thrown);
    }

    [Fact]
    public void RethrowIfCancellationPresent_NoCancellationInTheChain_ReturnsWithoutThrowing()
    {
        var failure = new InvalidOperationException("outer", new IOException("inner"));

        var thrown = Record.Exception(() => PluginReadFailureClassifier.RethrowIfCancellationPresent(failure));

        Assert.Null(thrown);
    }

    [Theory]
    [MemberData(nameof(CancellationWrappers))]
    public void CreateFailedPluginFailure_CancellationAnywhereInTheChain_ThrowsTheOriginalCancellation(string wrapper)
    {
        var cancellation = new OperationCanceledException("Plugin read cancelled.");
        var failure = WrapForCancellation(wrapper, cancellation);

        var thrown = Assert.Throws<OperationCanceledException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(
                failure,
                PluginName,
                PluginReadPhase.OpeningPlugin));

        Assert.Same(cancellation, thrown);
    }

    [Theory]
    [MemberData(nameof(CancellationWrappers))]
    public void ClassifyRecordIssue_CancellationAnywhereInTheChain_ThrowsTheOriginalCancellation(string wrapper)
    {
        var cancellation = new OperationCanceledException("Record read cancelled.");
        var failure = WrapForCancellation(wrapper, cancellation);

        var thrown = Assert.Throws<OperationCanceledException>(() =>
            PluginReadFailureClassifier.ClassifyRecordIssue(failure, PluginName));

        Assert.Same(cancellation, thrown);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Unresolvable Master chain search (ADR-0006, ADR-0016 rule 1).
    // ---------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Phases))]
    public void CreateFailedPluginFailure_MissingMasterNamedByMutagen_ThrowsUnresolvableMasterNamingIt(
        string phaseName)
    {
        var phase = Enum.Parse<PluginReadPhase>(phaseName);
        var failure = new MissingModException(ModKey.FromNameAndExtension("Starfield.esm"));

        var thrown = Assert.Throws<UnresolvableMasterException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(failure, PluginName, phase));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Equal("Starfield.esm", thrown.MasterName);
        Assert.Same(failure, thrown.InnerException);
    }

    [Theory]
    [MemberData(nameof(Phases))]
    public void CreateFailedPluginFailure_MasterFlagsLookupMissing_ThrowsUnresolvableMasterWithoutNamingAMaster(
        string phaseName)
    {
        var phase = Enum.Parse<PluginReadPhase>(phaseName);
        var failure = new MissingModMappingException("No master flags lookup was supplied.");

        var thrown = Assert.Throws<UnresolvableMasterException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(failure, PluginName, phase));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Null(thrown.MasterName);
        Assert.Same(failure, thrown.InnerException);
    }

    [Fact]
    public void CreateFailedPluginFailure_MissingMasterWrappingAListedCause_ThrowsUnresolvableMasterNamingIt()
    {
        var failure = new MissingModException(
            ModKey.FromNameAndExtension("Starfield.esm"),
            "Master could not be read.",
            new IOException("Master file is locked."));

        var thrown = Assert.Throws<UnresolvableMasterException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(
                failure,
                PluginName,
                PluginReadPhase.OpeningPlugin));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Equal("Starfield.esm", thrown.MasterName);
        Assert.Same(failure, thrown.InnerException);
    }

    [Theory]
    [MemberData(nameof(MasterFailureWrappersPerPhase))]
    public void CreateFailedPluginFailure_MissingMasterWrappedInTheChain_ThrowsUnresolvableMasterNamingIt(
        string wrapper,
        string phaseName)
    {
        var phase = Enum.Parse<PluginReadPhase>(phaseName);
        var missingMaster = new MissingModException(ModKey.FromNameAndExtension("Starfield.esm"));

        var thrown = Assert.Throws<UnresolvableMasterException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(
                Wrap(wrapper, missingMaster),
                PluginName,
                phase));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Equal("Starfield.esm", thrown.MasterName);
        Assert.Same(missingMaster, thrown.InnerException);
    }

    [Theory]
    [MemberData(nameof(MasterFailureWrappersPerPhase))]
    public void CreateFailedPluginFailure_MasterFlagsLookupMissingWrappedInTheChain_ThrowsUnresolvableMaster(
        string wrapper,
        string phaseName)
    {
        var phase = Enum.Parse<PluginReadPhase>(phaseName);
        var missingMapping = new MissingModMappingException("No master flags lookup was supplied.");

        var thrown = Assert.Throws<UnresolvableMasterException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(
                Wrap(wrapper, missingMapping),
                PluginName,
                phase));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Null(thrown.MasterName);
        Assert.Same(missingMapping, thrown.InnerException);
    }

    [Theory]
    [MemberData(nameof(MasterFailureWrappers))]
    public void ClassifyRecordIssue_MissingMasterWrappedInTheChain_ThrowsUnresolvableMasterNamingIt(string wrapper)
    {
        var missingMaster = new MissingModException(ModKey.FromNameAndExtension("Skyrim.esm"));

        var thrown = Assert.Throws<UnresolvableMasterException>(() =>
            PluginReadFailureClassifier.ClassifyRecordIssue(Wrap(wrapper, missingMaster), PluginName));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Equal("Skyrim.esm", thrown.MasterName);
        Assert.Same(missingMaster, thrown.InnerException);
    }

    [Theory]
    [MemberData(nameof(MasterFailureWrappers))]
    public void ClassifyRecordIssue_MasterFlagsLookupMissingWrappedInTheChain_ThrowsUnresolvableMaster(string wrapper)
    {
        var missingMapping = new MissingModMappingException("No master flags lookup was supplied.");

        var thrown = Assert.Throws<UnresolvableMasterException>(() =>
            PluginReadFailureClassifier.ClassifyRecordIssue(Wrap(wrapper, missingMapping), PluginName));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Null(thrown.MasterName);
        Assert.Same(missingMapping, thrown.InnerException);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Plugin-data families and enrichment wrapper look-through (ADR-0016 rules 2, 3 and 6).
    // ---------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(PluginDataFailureFamiliesPerPhase))]
    public void CreateFailedPluginFailure_PluginDataFailure_ReturnsPluginReadExceptionPreservingPhaseAndMessage(
        string family,
        string phaseName)
    {
        var phase = Enum.Parse<PluginReadPhase>(phaseName);
        var failure = CreatePluginDataFailure(family, "The Plugin data is unreadable.");

        var result = PluginReadFailureClassifier.CreateFailedPluginFailure(failure, PluginName, phase);

        Assert.Equal(phase, result.Phase);
        Assert.Equal(failure.Message, result.Message);
        Assert.Same(failure, result.InnerException);
    }

    [Theory]
    [MemberData(nameof(PluginDataFailureFamilies))]
    public void ClassifyRecordIssue_PluginDataFailure_ReturnsCausesMessage(string family)
    {
        var failure = CreatePluginDataFailure(family, "The record field is unreadable.");

        var diagnostic = PluginReadFailureClassifier.ClassifyRecordIssue(failure, PluginName);

        Assert.Equal(failure.Message, diagnostic);
    }

    [Theory]
    [MemberData(nameof(PluginDataFailureFamiliesBehindEachEnrichmentWrapper))]
    public void CreateFailedPluginFailure_PluginDataFailureBehindAnEnrichmentWrapper_ReportsTheCausesMessage(
        string family,
        string wrapper)
    {
        var cause = CreatePluginDataFailure(family, "Cause wording.");
        var failure = Wrap(wrapper, cause);

        var result = PluginReadFailureClassifier.CreateFailedPluginFailure(
            failure,
            PluginName,
            PluginReadPhase.OpeningPlugin);

        Assert.Equal(PluginReadPhase.OpeningPlugin, result.Phase);
        Assert.NotEqual(WrapperWording, cause.Message);
        Assert.Equal(cause.Message, result.Message);
        Assert.Same(failure, result.InnerException);
    }

    [Theory]
    [MemberData(nameof(PluginDataFailureFamiliesBehindEachEnrichmentWrapper))]
    public void ClassifyRecordIssue_PluginDataFailureBehindAnEnrichmentWrapper_ReturnsTheCausesMessage(
        string family,
        string wrapper)
    {
        var cause = CreatePluginDataFailure(family, "Cause wording.");
        var failure = Wrap(wrapper, cause);

        var diagnostic = PluginReadFailureClassifier.ClassifyRecordIssue(failure, PluginName);

        Assert.NotEqual(WrapperWording, cause.Message);
        Assert.Equal(cause.Message, diagnostic);
    }

    [Fact]
    public void CreateFailedPluginFailure_PluginDataFailureBehindStackedEnrichmentWrappers_ReportsTheCausesMessage()
    {
        var failure = Wrap(
            nameof(ModGroupsMalformedException),
            Wrap(nameof(RecordException), Wrap(nameof(SubrecordException), new IOException("Cause wording."))));

        var result = PluginReadFailureClassifier.CreateFailedPluginFailure(
            failure,
            PluginName,
            PluginReadPhase.ReadingRecords);

        Assert.Equal(PluginReadPhase.ReadingRecords, result.Phase);
        Assert.Equal("Cause wording.", result.Message);
        Assert.Same(failure, result.InnerException);
    }

    [Fact]
    public void CreateFailedPluginFailure_ListedCauseWithAnInnerException_ReportsTheListedCausesMessageNotTheDeepest()
    {
        var failure = Wrap(
            nameof(RecordException),
            new IOException("Cause wording.", new InvalidOperationException("Deepest wording.")));

        var result = PluginReadFailureClassifier.CreateFailedPluginFailure(
            failure,
            PluginName,
            PluginReadPhase.OpeningPlugin);

        Assert.Equal("Cause wording.", result.Message);
        Assert.Same(failure, result.InnerException);
    }

    [Fact]
    public void ClassifyRecordIssue_ListedCauseWithAnInnerException_ReturnsTheListedCausesMessageNotTheDeepest()
    {
        var failure = Wrap(
            nameof(RecordException),
            new IOException("Cause wording.", new InvalidOperationException("Deepest wording.")));

        var diagnostic = PluginReadFailureClassifier.ClassifyRecordIssue(failure, PluginName);

        Assert.Equal("Cause wording.", diagnostic);
    }

    [Fact]
    public void CreateFailedPluginFailure_BareSubrecordException_ReturnsPluginReadExceptionWithItsOwnMessage()
    {
        var failure = SubrecordException.Create("Subrecord is truncated.", new RecordType("EDID"));

        var result = PluginReadFailureClassifier.CreateFailedPluginFailure(
            failure,
            PluginName,
            PluginReadPhase.OpeningPlugin);

        Assert.Equal(PluginReadPhase.OpeningPlugin, result.Phase);
        Assert.Equal("Subrecord is truncated.", result.Message);
        Assert.Same(failure, result.InnerException);
    }

    [Fact]
    public void ClassifyRecordIssue_BareSubrecordException_ReturnsItsOwnMessage()
    {
        var failure = SubrecordException.Create("Subrecord is truncated.", new RecordType("EDID"));

        var diagnostic = PluginReadFailureClassifier.ClassifyRecordIssue(failure, PluginName);

        Assert.Equal("Subrecord is truncated.", diagnostic);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Unlisted causes and non-enrichment wrappers (ADR-0016 rules 3, 6 and 7).
    // ---------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Phases))]
    public void CreateFailedPluginFailure_UnlistedCause_ThrowsUnrecognizedPluginReadFailurePreservingPhase(
        string phaseName)
    {
        var phase = Enum.Parse<PluginReadPhase>(phaseName);
        var failure = new InvalidOperationException("Adapter state is broken.", new NullReferenceException());

        var thrown = Assert.Throws<UnrecognizedPluginReadFailureException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(failure, PluginName, phase));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Equal(phase, thrown.Phase);
        Assert.Equal("Adapter state is broken.", thrown.Message);
        Assert.Same(failure, thrown.InnerException);
    }

    [Fact]
    public void ClassifyRecordIssue_UnlistedCause_ThrowsUnrecognizedPluginReadFailureInReadingPhase()
    {
        var failure = new NullReferenceException("Mutagen defect.");

        var thrown = Assert.Throws<UnrecognizedPluginReadFailureException>(() =>
            PluginReadFailureClassifier.ClassifyRecordIssue(failure, PluginName));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Equal(PluginReadPhase.ReadingRecords, thrown.Phase);
        Assert.Equal("Mutagen defect.", thrown.Message);
        Assert.Same(failure, thrown.InnerException);
    }

    [Theory]
    [MemberData(nameof(EnrichmentWrappersPerPhase))]
    public void CreateFailedPluginFailure_UnlistedCauseBehindAnEnrichmentWrapper_ThrowsUnrecognizedWithCausesMessage(
        string wrapper,
        string phaseName)
    {
        var phase = Enum.Parse<PluginReadPhase>(phaseName);
        var cause = new NullReferenceException("Mutagen defect.");
        var failure = Wrap(wrapper, cause);

        var thrown = Assert.Throws<UnrecognizedPluginReadFailureException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(failure, PluginName, phase));

        Assert.NotEqual(cause.Message, failure.Message);
        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Equal(phase, thrown.Phase);
        Assert.Equal("Mutagen defect.", thrown.Message);
        Assert.Same(failure, thrown.InnerException);
    }

    [Theory]
    [MemberData(nameof(EnrichmentWrappers))]
    public void ClassifyRecordIssue_UnlistedCauseBehindAnEnrichmentWrapper_ThrowsUnrecognizedWithCausesMessage(
        string wrapper)
    {
        var cause = new NullReferenceException("Mutagen defect.");
        var failure = Wrap(wrapper, cause);

        var thrown = Assert.Throws<UnrecognizedPluginReadFailureException>(() =>
            PluginReadFailureClassifier.ClassifyRecordIssue(failure, PluginName));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Equal(PluginReadPhase.ReadingRecords, thrown.Phase);
        Assert.Equal("Mutagen defect.", thrown.Message);
        Assert.Same(failure, thrown.InnerException);
    }

    [Fact]
    public void CreateFailedPluginFailure_ListedCauseBehindAnUnrecognizedWrapper_ThrowsUnrecognizedPluginReadFailure()
    {
        var failure = Wrap(nameof(InvalidOperationException), new IOException("Cause wording."));

        var thrown = Assert.Throws<UnrecognizedPluginReadFailureException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(
                failure,
                PluginName,
                PluginReadPhase.OpeningPlugin));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Equal(PluginReadPhase.OpeningPlugin, thrown.Phase);
        Assert.Equal(WrapperWording, thrown.Message);
        Assert.Same(failure, thrown.InnerException);
    }

    [Fact]
    public void ClassifyRecordIssue_ListedCauseBehindAnUnrecognizedWrapper_ThrowsUnrecognizedPluginReadFailure()
    {
        var failure = Wrap(nameof(InvalidOperationException), CreateRecordException("Inner record failure."));

        var thrown = Assert.Throws<UnrecognizedPluginReadFailureException>(() =>
            PluginReadFailureClassifier.ClassifyRecordIssue(failure, PluginName));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Equal(PluginReadPhase.ReadingRecords, thrown.Phase);
        Assert.Equal(WrapperWording, thrown.Message);
        Assert.Same(failure, thrown.InnerException);
    }

    [Fact]
    public void CreateFailedPluginFailure_BareModGroupsMalformedWithoutACause_ThrowsUnrecognizedPluginReadFailure()
    {
        var failure = new ModGroupsMalformedException(ModKey.FromNameAndExtension(PluginName), "Groups malformed.");

        var thrown = Assert.Throws<UnrecognizedPluginReadFailureException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(
                failure,
                PluginName,
                PluginReadPhase.OpeningPlugin));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Equal(PluginReadPhase.OpeningPlugin, thrown.Phase);
        Assert.Same(failure, thrown.InnerException);
    }

    [Fact]
    public void ClassifyRecordIssue_BareModGroupsMalformedWithoutACause_ThrowsUnrecognizedPluginReadFailure()
    {
        var failure = new ModGroupsMalformedException(ModKey.FromNameAndExtension(PluginName), "Groups malformed.");

        var thrown = Assert.Throws<UnrecognizedPluginReadFailureException>(() =>
            PluginReadFailureClassifier.ClassifyRecordIssue(failure, PluginName));

        Assert.Equal(PluginName, thrown.PluginName);
        Assert.Equal(PluginReadPhase.ReadingRecords, thrown.Phase);
        Assert.Same(failure, thrown.InnerException);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Blank-message fallback to cause.GetType().Name.
    // ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateFailedPluginFailure_PluginDataCauseWithBlankMessage_FallsBackToCauseTypeName(string blankMessage)
    {
        var cause = new IOException(blankMessage);
        var failure = Wrap(nameof(RecordException), cause);

        var result = PluginReadFailureClassifier.CreateFailedPluginFailure(
            failure,
            PluginName,
            PluginReadPhase.OpeningPlugin);

        Assert.Equal(nameof(IOException), result.Message);
        Assert.Same(failure, result.InnerException);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ClassifyRecordIssue_PluginDataCauseWithBlankMessage_FallsBackToCauseTypeName(string blankMessage)
    {
        var cause = new InvalidDataException(blankMessage);

        var diagnostic = PluginReadFailureClassifier.ClassifyRecordIssue(cause, PluginName);

        Assert.Equal(nameof(InvalidDataException), diagnostic);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateFailedPluginFailure_UnlistedCauseWithBlankMessage_FallsBackToCauseTypeName(string blankMessage)
    {
        var cause = new InvalidOperationException(blankMessage);
        var failure = Wrap(nameof(ModGroupsMalformedException), cause);

        var thrown = Assert.Throws<UnrecognizedPluginReadFailureException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(
                failure,
                PluginName,
                PluginReadPhase.ReadingRecords));

        Assert.Equal(nameof(InvalidOperationException), thrown.Message);
        Assert.Same(failure, thrown.InnerException);
    }

    [Fact]
    public void ClassifyRecordIssue_UnlistedCauseWithNullMessageOverride_FallsBackToCauseTypeName()
    {
        var cause = new NullMessageException();

        var thrown = Assert.Throws<UnrecognizedPluginReadFailureException>(() =>
            PluginReadFailureClassifier.ClassifyRecordIssue(cause, PluginName));

        Assert.Equal(nameof(NullMessageException), thrown.Message);
        Assert.Same(cause, thrown.InnerException);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Argument guards.
    // ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void CreateFailedPluginFailure_NullFailure_ThrowsArgumentNullException()
    {
        var exception = Assert.Throws<ArgumentNullException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(
                null!,
                PluginName,
                PluginReadPhase.OpeningPlugin));

        Assert.Equal("failure", exception.ParamName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateFailedPluginFailure_BlankPluginName_ThrowsArgumentException(string? pluginName)
    {
        var exception = Assert.ThrowsAny<ArgumentException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(
                new IOException("Unreadable."),
                pluginName!,
                PluginReadPhase.OpeningPlugin));

        Assert.Equal("pluginName", exception.ParamName);
    }

    [Fact]
    public void CreateFailedPluginFailure_UndefinedPhase_ThrowsArgumentOutOfRangeViaGuard()
    {
        const PluginReadPhase undefinedPhase = (PluginReadPhase)999;

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            PluginReadFailureClassifier.CreateFailedPluginFailure(
                new IOException("Unreadable."),
                PluginName,
                undefinedPhase));

        Assert.Equal("phase", exception.ParamName);
        Assert.Equal(undefinedPhase, exception.ActualValue);
        Assert.StartsWith(PluginReadPhaseGuard.UnsupportedPhaseMessage, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ClassifyRecordIssue_NullFailure_ThrowsArgumentNullException()
    {
        var exception = Assert.Throws<ArgumentNullException>(() =>
            PluginReadFailureClassifier.ClassifyRecordIssue(null!, PluginName));

        Assert.Equal("failure", exception.ParamName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ClassifyRecordIssue_BlankPluginName_ThrowsArgumentException(string? pluginName)
    {
        var exception = Assert.ThrowsAny<ArgumentException>(() =>
            PluginReadFailureClassifier.ClassifyRecordIssue(
                new IOException("Unreadable."),
                pluginName!));

        Assert.Equal("pluginName", exception.ParamName);
    }

    private static RecordException CreateRecordException(string message)
    {
        return new RecordException(
            formKey: null,
            recordType: null,
            modKey: ModKey.FromNameAndExtension(PluginName),
            edid: null,
            message: message);
    }

    private static Exception CreatePluginDataFailure(string family, string message)
    {
        return family switch
        {
            nameof(MalformedDataException) => new MalformedDataException(message),
            nameof(RecordException) => CreateRecordException(message),
            nameof(ArgumentException) => new ArgumentException(message),
            nameof(OverflowException) => new OverflowException(message),
            nameof(IOException) => new IOException(message),
            nameof(UnauthorizedAccessException) => new UnauthorizedAccessException(message),
            nameof(InvalidDataException) => new InvalidDataException(message),
            nameof(IndexOutOfRangeException) => new IndexOutOfRangeException(message),
            nameof(RecordCollisionException) => new RecordCollisionException(
                ModKey.FromNameAndExtension(PluginName),
                new FormKey(ModKey.FromNameAndExtension(PluginName), 0x000800),
                typeof(INpcGetter)),
            _ => throw new ArgumentOutOfRangeException(nameof(family), family, "Unknown Plugin-data failure family.")
        };
    }

    private static Exception Wrap(string wrapper, Exception cause)
    {
        return wrapper switch
        {
            nameof(RecordException) => new RecordException(
                formKey: null,
                recordType: null,
                modKey: ModKey.FromNameAndExtension(PluginName),
                edid: null,
                message: WrapperWording,
                innerException: cause),
            nameof(SubrecordException) => new SubrecordException(
                new RecordType("EDID"),
                formKey: null,
                majorRecordType: null,
                modKey: null,
                edid: null,
                message: WrapperWording,
                innerException: cause),
            nameof(ModGroupsMalformedException) => new ModGroupsMalformedException(
                ModKey.FromNameAndExtension(PluginName),
                WrapperWording,
                cause),
            nameof(IOException) => new IOException(WrapperWording, cause),
            nameof(InvalidOperationException) => new InvalidOperationException(WrapperWording, cause),
            _ => throw new ArgumentOutOfRangeException(nameof(wrapper), wrapper, "Unknown wrapper.")
        };
    }

    private static Exception WrapForCancellation(string wrapper, OperationCanceledException cancellation)
    {
        return wrapper switch
        {
            nameof(TargetInvocationException) => new TargetInvocationException(cancellation),
            nameof(MissingModException) => new MissingModException(
                ModKey.FromNameAndExtension("Starfield.esm"),
                "Master read cancelled.",
                cancellation),
            _ => Wrap(wrapper, cancellation)
        };
    }

    private sealed class NullMessageException : Exception
    {
        public override string Message => null!;
    }
}
