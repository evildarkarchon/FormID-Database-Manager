using Avalonia.Platform.Storage;
using FormID_Database_Manager.Avalonia.Services;
using FormID_Database_Manager.Services;
using Moq;
using Xunit;

namespace FormID_Database_Manager.Avalonia.Tests;

public sealed class AvaloniaFileDialogServiceTests
{
    private const string MissingLocalPathMessage = "The selected location does not have a local file system path.";

    [Fact]
    public void Constructor_NullStorageProvider_ThrowsArgumentNullException()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => new AvaloniaFileDialogService(null!));

        Assert.Equal("storageProvider", exception.ParamName);
    }

    [Fact]
    public async Task SelectGameDirectory_WhenFolderSelected_UsesExpectedOptionsDisposesItemAndReturnsPath()
    {
        const string expectedPath = @"C:\Games\Skyrim Special Edition";
        FolderPickerOpenOptions? capturedOptions = null;
        var selectedFolder = CreateFolderMock(new Uri(expectedPath));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanPickFolder).Returns(true);
        storageProvider
            .Setup(provider => provider.OpenFolderPickerAsync(It.IsAny<FolderPickerOpenOptions>()))
            .Callback<FolderPickerOpenOptions>(options => capturedOptions = options)
            .ReturnsAsync([selectedFolder.Object]);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectGameDirectory();

        Assert.Equal(FileDialogResultKind.Success, result.Kind);
        Assert.Equal(expectedPath, result.Path);
        Assert.NotNull(capturedOptions);
        Assert.Equal("Select Game Directory", capturedOptions.Title);
        Assert.False(capturedOptions.AllowMultiple);
        Assert.Null(capturedOptions.SuggestedStartLocation);
        selectedFolder.Verify(folder => folder.Dispose(), Times.Once);
        storageProvider.Verify(
            provider => provider.TryGetWellKnownFolderAsync(It.IsAny<WellKnownFolder>()),
            Times.Never);
    }

    [Fact]
    public async Task SelectGameDirectory_WhenMultipleFoldersReturned_DisposesAllReturnedFolders()
    {
        const string firstPath = @"C:\Games\SkyrimSE";
        var firstFolder = CreateFolderMock(new Uri(firstPath));
        var secondFolder = CreateFolderMock(new Uri(@"C:\Games\Fallout4"));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanPickFolder).Returns(true);
        storageProvider
            .Setup(provider => provider.OpenFolderPickerAsync(It.IsAny<FolderPickerOpenOptions>()))
            .ReturnsAsync([firstFolder.Object, secondFolder.Object]);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectGameDirectory();

        Assert.Equal(FileDialogResultKind.Success, result.Kind);
        Assert.Equal(firstPath, result.Path);
        firstFolder.Verify(folder => folder.Dispose(), Times.Once);
        secondFolder.Verify(folder => folder.Dispose(), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectGameDirectory_WhenPickerReturnsNoSelection_ReturnsCancelled(bool returnNullList)
    {
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanPickFolder).Returns(true);
        storageProvider
            .Setup(provider => provider.OpenFolderPickerAsync(It.IsAny<FolderPickerOpenOptions>()))
            .ReturnsAsync(returnNullList ? null! : Array.Empty<IStorageFolder>());

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectGameDirectory();

        Assert.Equal(FileDialogResultKind.Cancelled, result.Kind);
    }

    [Fact]
    public async Task SelectGameDirectory_WhenSelectedFolderHasNoLocalPath_DisposesFolderAndReturnsFailure()
    {
        var nonLocalFolder = CreateFolderMock(new Uri("content://provider/games/skyrim"));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanPickFolder).Returns(true);
        storageProvider
            .Setup(provider => provider.OpenFolderPickerAsync(It.IsAny<FolderPickerOpenOptions>()))
            .ReturnsAsync([nonLocalFolder.Object]);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectGameDirectory();

        Assert.Equal(FileDialogResultKind.Failure, result.Kind);
        Assert.Equal(MissingLocalPathMessage, result.ErrorMessage);
        nonLocalFolder.Verify(folder => folder.Dispose(), Times.Once);
    }

    [Fact]
    public async Task SelectGameDirectory_WhenCanPickFolderIsFalse_ReturnsFailureWithoutOpeningPicker()
    {
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanPickFolder).Returns(false);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectGameDirectory();

        Assert.Equal(FileDialogResultKind.Failure, result.Kind);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        storageProvider.Verify(
            provider => provider.OpenFolderPickerAsync(It.IsAny<FolderPickerOpenOptions>()),
            Times.Never);
    }

    [Theory]
    [InlineData("Folder picker failed.", "Folder picker failed.")]
    [InlineData("   ", nameof(InvalidOperationException))]
    public async Task SelectGameDirectory_WhenPickerThrows_ReturnsFailureWithExpectedMessage(
        string thrownMessage,
        string expectedMessage)
    {
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanPickFolder).Returns(true);
        storageProvider
            .Setup(provider => provider.OpenFolderPickerAsync(It.IsAny<FolderPickerOpenOptions>()))
            .ThrowsAsync(new InvalidOperationException(thrownMessage));

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectGameDirectory();

        Assert.Equal(FileDialogResultKind.Failure, result.Kind);
        Assert.Equal(expectedMessage, result.ErrorMessage);
    }

    [Fact]
    public async Task SelectDatabaseFile_WhenFileSelected_UsesExpectedOptionsDocumentsStartLocationAndDisposesResources()
    {
        const string expectedPath = @"C:\Databases\FormIDs.db";
        FilePickerSaveOptions? capturedOptions = null;
        var documentsFolder = CreateFolderMock(new Uri(@"C:\Users\Test\Documents"));
        var savedFile = CreateFileMock(new Uri(expectedPath));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanSave).Returns(true);
        storageProvider
            .Setup(provider => provider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents))
            .ReturnsAsync(documentsFolder.Object);
        storageProvider
            .Setup(provider => provider.SaveFilePickerAsync(It.IsAny<FilePickerSaveOptions>()))
            .Callback<FilePickerSaveOptions>(options => capturedOptions = options)
            .ReturnsAsync(savedFile.Object);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectDatabaseFile();

        Assert.Equal(FileDialogResultKind.Success, result.Kind);
        Assert.Equal(expectedPath, result.Path);
        Assert.NotNull(capturedOptions);
        Assert.Equal("Select Database File", capturedOptions.Title);
        Assert.Equal("FormIDs.db", capturedOptions.SuggestedFileName);
        Assert.Equal("db", capturedOptions.DefaultExtension);
        Assert.False(capturedOptions.ShowOverwritePrompt);
        Assert.Same(documentsFolder.Object, capturedOptions.SuggestedStartLocation);
        var fileType = Assert.Single(capturedOptions.FileTypeChoices!);
        Assert.Equal("Database Files", fileType.Name);
        Assert.Equal(["*.db"], fileType.Patterns);
        savedFile.Verify(file => file.Dispose(), Times.Once);
        documentsFolder.Verify(folder => folder.Dispose(), Times.Once);
    }

    [Fact]
    public async Task SelectDatabaseFile_WhenPickerReturnsNull_DisposesStartLocationAndReturnsCancelled()
    {
        var documentsFolder = CreateFolderMock(new Uri(@"C:\Users\Test\Documents"));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanSave).Returns(true);
        storageProvider
            .Setup(provider => provider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents))
            .ReturnsAsync(documentsFolder.Object);
        storageProvider
            .Setup(provider => provider.SaveFilePickerAsync(It.IsAny<FilePickerSaveOptions>()))
            .ReturnsAsync((IStorageFile?)null);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectDatabaseFile();

        Assert.Equal(FileDialogResultKind.Cancelled, result.Kind);
        documentsFolder.Verify(folder => folder.Dispose(), Times.Once);
    }

    [Fact]
    public async Task SelectDatabaseFile_WhenSelectedFileHasNoLocalPath_DisposesResourcesAndReturnsFailure()
    {
        var documentsFolder = CreateFolderMock(new Uri(@"C:\Users\Test\Documents"));
        var nonLocalFile = CreateFileMock(new Uri("content://provider/databases/FormIDs.db"));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanSave).Returns(true);
        storageProvider
            .Setup(provider => provider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents))
            .ReturnsAsync(documentsFolder.Object);
        storageProvider
            .Setup(provider => provider.SaveFilePickerAsync(It.IsAny<FilePickerSaveOptions>()))
            .ReturnsAsync(nonLocalFile.Object);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectDatabaseFile();

        Assert.Equal(FileDialogResultKind.Failure, result.Kind);
        Assert.Equal(MissingLocalPathMessage, result.ErrorMessage);
        nonLocalFile.Verify(file => file.Dispose(), Times.Once);
        documentsFolder.Verify(folder => folder.Dispose(), Times.Once);
    }

    [Fact]
    public async Task SelectDatabaseFile_WhenCanSaveIsFalse_ReturnsFailureWithoutLookingUpDocumentsOrOpeningPicker()
    {
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanSave).Returns(false);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectDatabaseFile();

        Assert.Equal(FileDialogResultKind.Failure, result.Kind);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        storageProvider.Verify(
            provider => provider.TryGetWellKnownFolderAsync(It.IsAny<WellKnownFolder>()),
            Times.Never);
        storageProvider.Verify(
            provider => provider.SaveFilePickerAsync(It.IsAny<FilePickerSaveOptions>()),
            Times.Never);
    }

    [Theory]
    [InlineData("Save dialog crashed.", "Save dialog crashed.")]
    [InlineData(" \t ", nameof(InvalidOperationException))]
    public async Task SelectDatabaseFile_WhenPickerThrows_DisposesStartLocationAndReturnsFailure(
        string thrownMessage,
        string expectedMessage)
    {
        var documentsFolder = CreateFolderMock(new Uri(@"C:\Users\Test\Documents"));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanSave).Returns(true);
        storageProvider
            .Setup(provider => provider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents))
            .ReturnsAsync(documentsFolder.Object);
        storageProvider
            .Setup(provider => provider.SaveFilePickerAsync(It.IsAny<FilePickerSaveOptions>()))
            .ThrowsAsync(new InvalidOperationException(thrownMessage));

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectDatabaseFile();

        Assert.Equal(FileDialogResultKind.Failure, result.Kind);
        Assert.Equal(expectedMessage, result.ErrorMessage);
        documentsFolder.Verify(folder => folder.Dispose(), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectDatabaseFile_WhenDocumentsLookupUnavailable_FallsBackToNullStartLocation(
        bool throwOnDocumentsLookup)
    {
        const string expectedPath = @"C:\Databases\FormIDs.db";
        FilePickerSaveOptions? capturedOptions = null;
        var savedFile = CreateFileMock(new Uri(expectedPath));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanSave).Returns(true);
        if (throwOnDocumentsLookup)
        {
            storageProvider
                .Setup(provider => provider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents))
                .ThrowsAsync(new IOException("Redirected Documents folder unavailable."));
        }
        else
        {
            storageProvider
                .Setup(provider => provider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents))
                .ReturnsAsync((IStorageFolder?)null);
        }

        storageProvider
            .Setup(provider => provider.SaveFilePickerAsync(It.IsAny<FilePickerSaveOptions>()))
            .Callback<FilePickerSaveOptions>(options => capturedOptions = options)
            .ReturnsAsync(savedFile.Object);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectDatabaseFile();

        Assert.Equal(FileDialogResultKind.Success, result.Kind);
        Assert.Equal(expectedPath, result.Path);
        Assert.NotNull(capturedOptions);
        Assert.Null(capturedOptions.SuggestedStartLocation);
        savedFile.Verify(file => file.Dispose(), Times.Once);
    }

    [Fact]
    public async Task SelectFormIdListFile_WhenFileSelected_UsesExpectedOptionsDocumentsStartLocationAndDisposesResources()
    {
        const string expectedPath = @"C:\Lists\FormIDs.txt";
        FilePickerOpenOptions? capturedOptions = null;
        var documentsFolder = CreateFolderMock(new Uri(@"C:\Users\Test\Documents"));
        var selectedFile = CreateFileMock(new Uri(expectedPath));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanOpen).Returns(true);
        storageProvider
            .Setup(provider => provider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents))
            .ReturnsAsync(documentsFolder.Object);
        storageProvider
            .Setup(provider => provider.OpenFilePickerAsync(It.IsAny<FilePickerOpenOptions>()))
            .Callback<FilePickerOpenOptions>(options => capturedOptions = options)
            .ReturnsAsync([selectedFile.Object]);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectFormIdListFile();

        Assert.Equal(FileDialogResultKind.Success, result.Kind);
        Assert.Equal(expectedPath, result.Path);
        Assert.NotNull(capturedOptions);
        Assert.Equal("Select FormID List File", capturedOptions.Title);
        Assert.False(capturedOptions.AllowMultiple);
        Assert.Same(documentsFolder.Object, capturedOptions.SuggestedStartLocation);
        var fileType = Assert.Single(capturedOptions.FileTypeFilter!);
        Assert.Equal("Text Files", fileType.Name);
        Assert.Equal(["*.txt"], fileType.Patterns);
        selectedFile.Verify(file => file.Dispose(), Times.Once);
        documentsFolder.Verify(folder => folder.Dispose(), Times.Once);
    }

    [Fact]
    public async Task SelectFormIdListFile_WhenMultipleFilesReturned_DisposesAllReturnedFilesAndStartLocation()
    {
        const string firstPath = @"C:\Lists\First.txt";
        var documentsFolder = CreateFolderMock(new Uri(@"C:\Users\Test\Documents"));
        var firstFile = CreateFileMock(new Uri(firstPath));
        var secondFile = CreateFileMock(new Uri(@"C:\Lists\Second.txt"));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanOpen).Returns(true);
        storageProvider
            .Setup(provider => provider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents))
            .ReturnsAsync(documentsFolder.Object);
        storageProvider
            .Setup(provider => provider.OpenFilePickerAsync(It.IsAny<FilePickerOpenOptions>()))
            .ReturnsAsync([firstFile.Object, secondFile.Object]);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectFormIdListFile();

        Assert.Equal(FileDialogResultKind.Success, result.Kind);
        Assert.Equal(firstPath, result.Path);
        firstFile.Verify(file => file.Dispose(), Times.Once);
        secondFile.Verify(file => file.Dispose(), Times.Once);
        documentsFolder.Verify(folder => folder.Dispose(), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectFormIdListFile_WhenPickerReturnsNoSelection_DisposesStartLocationAndReturnsCancelled(
        bool returnNullList)
    {
        var documentsFolder = CreateFolderMock(new Uri(@"C:\Users\Test\Documents"));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanOpen).Returns(true);
        storageProvider
            .Setup(provider => provider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents))
            .ReturnsAsync(documentsFolder.Object);
        storageProvider
            .Setup(provider => provider.OpenFilePickerAsync(It.IsAny<FilePickerOpenOptions>()))
            .ReturnsAsync(returnNullList ? null! : Array.Empty<IStorageFile>());

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectFormIdListFile();

        Assert.Equal(FileDialogResultKind.Cancelled, result.Kind);
        documentsFolder.Verify(folder => folder.Dispose(), Times.Once);
    }

    [Fact]
    public async Task SelectFormIdListFile_WhenSelectedFileHasNoLocalPath_DisposesResourcesAndReturnsFailure()
    {
        var documentsFolder = CreateFolderMock(new Uri(@"C:\Users\Test\Documents"));
        var nonLocalFile = CreateFileMock(new Uri("content://provider/lists/FormIDs.txt"));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanOpen).Returns(true);
        storageProvider
            .Setup(provider => provider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents))
            .ReturnsAsync(documentsFolder.Object);
        storageProvider
            .Setup(provider => provider.OpenFilePickerAsync(It.IsAny<FilePickerOpenOptions>()))
            .ReturnsAsync([nonLocalFile.Object]);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectFormIdListFile();

        Assert.Equal(FileDialogResultKind.Failure, result.Kind);
        Assert.Equal(MissingLocalPathMessage, result.ErrorMessage);
        nonLocalFile.Verify(file => file.Dispose(), Times.Once);
        documentsFolder.Verify(folder => folder.Dispose(), Times.Once);
    }

    [Fact]
    public async Task SelectFormIdListFile_WhenCanOpenIsFalse_ReturnsFailureWithoutLookingUpDocumentsOrOpeningPicker()
    {
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanOpen).Returns(false);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectFormIdListFile();

        Assert.Equal(FileDialogResultKind.Failure, result.Kind);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        storageProvider.Verify(
            provider => provider.TryGetWellKnownFolderAsync(It.IsAny<WellKnownFolder>()),
            Times.Never);
        storageProvider.Verify(
            provider => provider.OpenFilePickerAsync(It.IsAny<FilePickerOpenOptions>()),
            Times.Never);
    }

    [Theory]
    [InlineData("Open dialog failed.", "Open dialog failed.")]
    [InlineData("   ", nameof(InvalidOperationException))]
    public async Task SelectFormIdListFile_WhenPickerThrows_DisposesStartLocationAndReturnsFailure(
        string thrownMessage,
        string expectedMessage)
    {
        var documentsFolder = CreateFolderMock(new Uri(@"C:\Users\Test\Documents"));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanOpen).Returns(true);
        storageProvider
            .Setup(provider => provider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents))
            .ReturnsAsync(documentsFolder.Object);
        storageProvider
            .Setup(provider => provider.OpenFilePickerAsync(It.IsAny<FilePickerOpenOptions>()))
            .ThrowsAsync(new InvalidOperationException(thrownMessage));

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectFormIdListFile();

        Assert.Equal(FileDialogResultKind.Failure, result.Kind);
        Assert.Equal(expectedMessage, result.ErrorMessage);
        documentsFolder.Verify(folder => folder.Dispose(), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectFormIdListFile_WhenDocumentsLookupUnavailable_FallsBackToNullStartLocation(
        bool throwOnDocumentsLookup)
    {
        const string expectedPath = @"C:\Lists\FormIDs.txt";
        FilePickerOpenOptions? capturedOptions = null;
        var selectedFile = CreateFileMock(new Uri(expectedPath));
        var storageProvider = new Mock<IStorageProvider>(MockBehavior.Strict);
        storageProvider.SetupGet(provider => provider.CanOpen).Returns(true);
        if (throwOnDocumentsLookup)
        {
            storageProvider
                .Setup(provider => provider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents))
                .ThrowsAsync(new UnauthorizedAccessException("Documents folder denied."));
        }
        else
        {
            storageProvider
                .Setup(provider => provider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents))
                .ReturnsAsync((IStorageFolder?)null);
        }

        storageProvider
            .Setup(provider => provider.OpenFilePickerAsync(It.IsAny<FilePickerOpenOptions>()))
            .Callback<FilePickerOpenOptions>(options => capturedOptions = options)
            .ReturnsAsync([selectedFile.Object]);

        var service = new AvaloniaFileDialogService(storageProvider.Object);

        var result = await service.SelectFormIdListFile();

        Assert.Equal(FileDialogResultKind.Success, result.Kind);
        Assert.Equal(expectedPath, result.Path);
        Assert.NotNull(capturedOptions);
        Assert.Null(capturedOptions.SuggestedStartLocation);
        selectedFile.Verify(file => file.Dispose(), Times.Once);
    }

    private static Mock<IStorageFolder> CreateFolderMock(Uri path)
    {
        var folder = new Mock<IStorageFolder>(MockBehavior.Strict);
        folder.SetupGet(item => item.Path).Returns(path);
        folder.Setup(item => item.Dispose());
        return folder;
    }

    private static Mock<IStorageFile> CreateFileMock(Uri path)
    {
        var file = new Mock<IStorageFile>(MockBehavior.Strict);
        file.SetupGet(item => item.Path).Returns(path);
        file.Setup(item => item.Dispose());
        return file;
    }
}
