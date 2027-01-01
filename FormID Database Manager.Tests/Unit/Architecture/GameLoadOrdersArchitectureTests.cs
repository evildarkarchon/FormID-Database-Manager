using System.Reflection;
using FormID_Database_Manager.Services;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Xunit;

namespace FormID_Database_Manager.Tests.Unit.Architecture;

public sealed class GameLoadOrdersArchitectureTests
{
    /// <summary>
    ///     Pins the single production implementation and the two role-oriented operations of the highest seam.
    /// </summary>
    [Fact]
    public void CoreAssembly_GameLoadOrdersContract_HasOneProductionImplementationAndExactlyTwoRoleOperations()
    {
        var contract = typeof(IGameLoadOrders);
        var implementations = contract.Assembly
            .GetTypes()
            .Where(type => !type.IsAbstract && contract.IsAssignableFrom(type))
            .ToArray();
        var operations = contract.GetMethods(BindingFlags.Instance | BindingFlags.Public);

        Assert.Equal([typeof(GameLoadOrders)], implementations);
        Assert.Equal(
            [nameof(IGameLoadOrders.DiscoverAvailablePluginsAsync), nameof(IGameLoadOrders.PrepareSelectedPlugins)],
            operations.Select(method => method.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>
    ///     Prevents Boolean policy and Mutagen listing, style, or binary-read types from leaking through the seam.
    /// </summary>
    [Fact]
    public void GameLoadOrdersContract_RoleOperations_ExposeNoBooleanOrMutagenPreparationTypes()
    {
        var operations = typeof(IGameLoadOrders).GetMethods(BindingFlags.Instance | BindingFlags.Public);
        var exposedTypes = operations
            .SelectMany(operation => operation.GetParameters().Select(parameter => parameter.ParameterType)
                .Append(operation.ReturnType))
            .SelectMany(type => ExpandPublicContractTypes(type, typeof(IGameLoadOrders).Assembly))
            .ToArray();
        var forbiddenTypes = new[]
        {
            typeof(bool),
            typeof(ILoadOrderListingGetter),
            typeof(IModMasterStyledGetter),
            typeof(BinaryReadParameters)
        };

        Assert.DoesNotContain(
            exposedTypes,
            exposedType => forbiddenTypes.Any(forbiddenType => forbiddenType.IsAssignableFrom(exposedType)));
    }

    /// <summary>
    ///     Pins direct Plugin List and Plugin Ingestion use of the highest Game Load Orders seam.
    /// </summary>
    [Fact]
    public void LiveCallers_GameLoadOrdersSeam_UseRoleOperationsDirectly()
    {
        var servicesDirectory = Path.Combine(FindRepositoryRoot(), "FormID Database Manager.Core", "Services");
        var pluginListSource = File.ReadAllText(Path.Combine(servicesDirectory, "PluginList.cs"));
        var ingestionSource = File.ReadAllText(Path.Combine(servicesDirectory, "PluginIngestion.cs"));

        Assert.Contains("IGameLoadOrders", pluginListSource, StringComparison.Ordinal);
        Assert.Contains("DiscoverAvailablePluginsAsync", pluginListSource, StringComparison.Ordinal);
        Assert.Contains("IGameLoadOrders", ingestionSource, StringComparison.Ordinal);
        Assert.Contains("PrepareSelectedPlugins", ingestionSource, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Pins the live Plugin read seam to one operation taking one intact ready selected-Plugin case, without
    ///     exposing binary preparation or any Mutagen type.
    /// </summary>
    [Fact]
    public void PluginReaderContract_LiveOperation_AcceptsOnlyPreparedReadyCase()
    {
        var contractOperation = Assert.Single(typeof(IPluginReader).GetMethods());
        var productionOperation = Assert.Single(typeof(MutagenPluginReader).GetMethods(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly));
        var contractParameter = Assert.Single(contractOperation.GetParameters());
        var productionParameter = Assert.Single(productionOperation.GetParameters());

        Assert.Equal(nameof(IPluginReader.Open), contractOperation.Name);
        Assert.Equal(nameof(IPluginReader.Open), productionOperation.Name);
        Assert.Equal(typeof(SelectedPluginReady), contractParameter.ParameterType);
        Assert.Equal(typeof(SelectedPluginReady), productionParameter.ParameterType);
        Assert.Equal(typeof(IOpenedPlugin), contractOperation.ReturnType);
    }

    /// <summary>
    ///     Pins the opened Plugin's read operation to application-owned FormID records, so records leave the Plugin
    ///     read seam as FormIDs and Entries and no Mutagen record type crosses it (ADR-0015).
    /// </summary>
    [Fact]
    public void OpenedPluginContract_ReadRecords_ReturnsFormIdRecords()
    {
        var readOperation = typeof(IOpenedPlugin).GetMethod(nameof(IOpenedPlugin.ReadRecords));

        Assert.NotNull(readOperation);
        Assert.Equal(typeof(IEnumerable<FormIdRecord>), readOperation.ReturnType);
    }

    /// <summary>
    ///     Pins one cohesive lower environment seam and prevents the retired delegate-bundle substitution shape.
    /// </summary>
    [Fact]
    public void GameLoadOrdersConstruction_RetiredDelegateBundle_DoesNotReappear()
    {
        var moduleConstructors = typeof(GameLoadOrders).GetConstructors(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var delegateParameters = moduleConstructors
            .Concat(typeof(GameLoadOrderEnvironment).GetConstructors(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            .SelectMany(constructor => constructor.GetParameters())
            .Where(parameter => typeof(Delegate).IsAssignableFrom(parameter.ParameterType))
            .ToArray();

        Assert.Empty(delegateParameters);
    }

    /// <summary>
    ///     Pins <see cref="PluginIngestion" /> to its exact two internal constructors: the production composition entry
    ///     point pairing <see cref="IGameLoadOrders" /> with the production Plugin reader, and the two-dependency seam
    ///     taking <see cref="IGameLoadOrders" /> and <see cref="IPluginReader" /> (ADR-0008, ADR-0015, ADR-0017).
    /// </summary>
    [Fact]
    public void PluginIngestionProductionComposition_HighestGameLoadOrdersSeam_HasMatchedEntryPoint()
    {
        var constructors = typeof(PluginIngestion).GetConstructors(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var parameterLists = constructors
            .Select(static constructor =>
                constructor.GetParameters().Select(static parameter => parameter.ParameterType).ToArray())
            .OrderBy(static parameters => parameters.Length)
            .ToArray();

        Assert.All(constructors, static constructor => Assert.True(constructor.IsAssembly));
        Assert.Collection(
            parameterLists,
            parameters => Assert.Equal([typeof(IGameLoadOrders)], parameters),
            parameters => Assert.Equal([typeof(IGameLoadOrders), typeof(IPluginReader)], parameters));
    }

    /// <summary>
    ///     Keeps the Plugin reader, Mutagen record types, and FormID Record Store boundary types outside Game Load
    ///     Orders without pinning its private helpers or exact environment calls.
    /// </summary>
    [Fact]
    public void GameLoadOrdersSources_PreparationOwnership_ReferencesNoPluginReaderRecordOrStoreBoundaries()
    {
        var servicesDirectory = Path.Combine(FindRepositoryRoot(), "FormID Database Manager.Core", "Services");
        var source = string.Join(
            Environment.NewLine,
            File.ReadAllText(Path.Combine(servicesDirectory, "GameLoadOrders.cs")),
            File.ReadAllText(Path.Combine(servicesDirectory, "GameLoadOrderEnvironment.cs")));

        Assert.DoesNotContain("IPluginReader", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IOpenedPlugin", source, StringComparison.Ordinal);
        Assert.DoesNotContain("MutagenPluginReader", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IModDisposeGetter", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IMajorRecordGetter", source, StringComparison.Ordinal);
        Assert.DoesNotContain("IFormIdRecordStoreSession", source, StringComparison.Ordinal);
        Assert.DoesNotContain("FormIdRecordStore", source, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Expands wrappers, application-owned public result properties, and dynamically discovered result cases so a
    ///     forbidden type cannot hide behind the highest seam without pinning those cases as records or classes.
    /// </summary>
    /// <param name="rootType">The role-operation type shape to expand.</param>
    /// <param name="applicationAssembly">The assembly whose application-owned result surfaces are traversed.</param>
    /// <returns>Every wrapper, result case, and public data type exposed through the role operation.</returns>
    private static IEnumerable<Type> ExpandPublicContractTypes(Type rootType, Assembly applicationAssembly)
    {
        var pending = new Stack<Type>();
        var visited = new HashSet<Type>();
        pending.Push(rootType);

        while (pending.TryPop(out var type))
        {
            if (!visited.Add(type))
            {
                continue;
            }

            yield return type;

            if (type.HasElementType && type.GetElementType() is { } elementType)
            {
                pending.Push(elementType);
            }

            foreach (var genericArgument in type.GetGenericArguments())
            {
                pending.Push(genericArgument);
            }

            if (type.Assembly != applicationAssembly)
            {
                continue;
            }

            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                pending.Push(property.PropertyType);
            }

            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                pending.Push(field.FieldType);
            }

            foreach (var resultCase in applicationAssembly.GetTypes()
                         .Where(candidate => candidate != type && type.IsAssignableFrom(candidate)))
            {
                pending.Push(resultCase);
            }
        }
    }

    /// <summary>
    ///     Locates the repository root from the architecture-test output directory.
    /// </summary>
    /// <returns>The repository root containing the solution file.</returns>
    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FormID Database Manager.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Could not locate repository root from the test output directory.");
    }
}
