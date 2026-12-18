using System.Collections;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Interactivity;

namespace FormID_Database_Manager.Avalonia.Controls;

/// <summary>
///     Identifies the visual severity level rendered by a <see cref="MessageBanner" />.
/// </summary>
public enum MessageBannerSeverity
{
    /// <summary>
    ///     Informational feedback.
    /// </summary>
    Informational,

    /// <summary>
    ///     Non-fatal warning feedback.
    /// </summary>
    Warning,

    /// <summary>
    ///     Error feedback.
    /// </summary>
    Error
}

/// <summary>
///     Displays a closable notification banner bound to a read-only message collection without mutating Core state.
/// </summary>
[PseudoClasses(":informational", ":warning", ":error")]
public partial class MessageBanner : UserControl
{
    /// <summary>
    ///     Defines the <see cref="Severity" /> property.
    /// </summary>
    public static readonly StyledProperty<MessageBannerSeverity> SeverityProperty =
        AvaloniaProperty.Register<MessageBanner, MessageBannerSeverity>(
            nameof(Severity),
            MessageBannerSeverity.Informational);

    /// <summary>
    ///     Defines the <see cref="Title" /> property.
    /// </summary>
    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<MessageBanner, string>(nameof(Title), string.Empty);

    /// <summary>
    ///     Defines the <see cref="IsOpen" /> property.
    /// </summary>
    public static readonly StyledProperty<bool> IsOpenProperty =
        AvaloniaProperty.Register<MessageBanner, bool>(nameof(IsOpen));

    /// <summary>
    ///     Defines the <see cref="IsClosable" /> property.
    /// </summary>
    public static readonly StyledProperty<bool> IsClosableProperty =
        AvaloniaProperty.Register<MessageBanner, bool>(nameof(IsClosable), true);

    /// <summary>
    ///     Defines the <see cref="ItemsSource" /> property.
    /// </summary>
    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<MessageBanner, IEnumerable?>(nameof(ItemsSource));

    // View-local dismissal preserves ADR-0014 read-only Message Lists and Mode=OneWay IsOpen bindings:
    // closing hides the banner locally without writing back to IsOpen or clearing Core state, and
    // reopens automatically when IsOpen transitions false -> true or ItemsSource raises Add/Reset.
    private bool _isDismissed;
    private bool _isDetached;
    private INotifyCollectionChanged? _observedCollection;

    /// <summary>
    ///     Initializes a new <see cref="MessageBanner" /> instance.
    /// </summary>
    public MessageBanner()
    {
        InitializeComponent();
        UpdateSeverityPseudoClasses(Severity);
        UpdateCloseButtonAutomationName(Title);
        UpdateBannerVisibility();
    }

    /// <summary>
    ///     Gets or sets the banner's visual severity.
    /// </summary>
    public MessageBannerSeverity Severity
    {
        get => GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    /// <summary>
    ///     Gets or sets the banner heading text.
    /// </summary>
    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>
    ///     Gets or sets whether the underlying source currently has messages to show.
    /// </summary>
    public bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    /// <summary>
    ///     Gets or sets whether the close button is displayed.
    /// </summary>
    public bool IsClosable
    {
        get => GetValue(IsClosableProperty);
        set => SetValue(IsClosableProperty, value);
    }

    /// <summary>
    ///     Gets or sets the sequence of message strings displayed in the banner body.
    /// </summary>
    public IEnumerable? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SeverityProperty)
        {
            UpdateSeverityPseudoClasses(change.GetNewValue<MessageBannerSeverity>());
        }
        else if (change.Property == TitleProperty)
        {
            UpdateCloseButtonAutomationName(change.GetNewValue<string>());
        }
        else if (change.Property == IsOpenProperty)
        {
            var wasOpen = change.GetOldValue<bool>();
            var isOpen = change.GetNewValue<bool>();
            if (!wasOpen && isOpen)
            {
                _isDismissed = false;
            }

            UpdateBannerVisibility();
        }
        else if (change.Property == ItemsSourceProperty)
        {
            DetachCollectionChanged();
            if (!_isDetached)
            {
                AttachCollectionChanged(change.GetNewValue<IEnumerable?>());
            }
        }
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isDetached = false;
        AttachCollectionChanged(ItemsSource);
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isDetached = true;
        DetachCollectionChanged();
        base.OnDetachedFromVisualTree(e);
    }

    private void CloseButton_Click(object? sender, RoutedEventArgs e)
    {
        _isDismissed = true;
        UpdateBannerVisibility();
    }

    private void ObservedCollection_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Reset)
        {
            _isDismissed = false;
            UpdateBannerVisibility();
        }
    }

    private void AttachCollectionChanged(IEnumerable? itemsSource)
    {
        var notifyCollection = itemsSource as INotifyCollectionChanged;
        if (ReferenceEquals(_observedCollection, notifyCollection))
        {
            return;
        }

        DetachCollectionChanged();
        if (notifyCollection is not null)
        {
            notifyCollection.CollectionChanged += ObservedCollection_CollectionChanged;
            _observedCollection = notifyCollection;
        }
    }

    private void DetachCollectionChanged()
    {
        if (_observedCollection is not null)
        {
            _observedCollection.CollectionChanged -= ObservedCollection_CollectionChanged;
            _observedCollection = null;
        }
    }

    private void UpdateSeverityPseudoClasses(MessageBannerSeverity severity)
    {
        PseudoClasses.Set(":informational", severity == MessageBannerSeverity.Informational);
        PseudoClasses.Set(":warning", severity == MessageBannerSeverity.Warning);
        PseudoClasses.Set(":error", severity == MessageBannerSeverity.Error);
    }

    private void UpdateCloseButtonAutomationName(string? title)
    {
        if (CloseButton is null)
        {
            return;
        }

        var trimmedTitle = title?.Trim();
        var accessibleName = string.IsNullOrEmpty(trimmedTitle)
            ? "Close"
            : $"Close {trimmedTitle}";
        AutomationProperties.SetName(CloseButton, accessibleName);
    }

    private void UpdateBannerVisibility()
    {
        SetCurrentValue(IsVisibleProperty, IsOpen && !_isDismissed);
    }
}
