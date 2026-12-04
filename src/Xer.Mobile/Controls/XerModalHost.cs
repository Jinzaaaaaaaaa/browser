using Microsoft.Maui.Controls.Shapes;

namespace Xer.Mobile.Controls;

/// <summary>
/// Custom dark/light monochrome modal overlay host for menus, selectors, prompts, and confirmations.
/// Replaces native Android gray alert/picker dialogs while preserving keyboard focus and Back dismissal.
/// </summary>
public sealed class XerModalHost : Grid
{
    private readonly Border _card;
    private readonly ContentView _bodyHost;
    private readonly Label _titleLabel;
    private readonly XerIconButton _closeButton;
    private Action? _onDismissed;

    public bool IsModalOpen => IsVisible;

    public XerModalHost()
    {
        IsVisible = false;
        InputTransparent = false;
        SetDynamicResource(BackgroundColorProperty, "ModalBackdropColor");

        var backdropTap = new TapGestureRecognizer();
        backdropTap.Tapped += (_, _) => Dismiss();
        GestureRecognizers.Add(backdropTap);

        _titleLabel = new Label
        {
            FontSize = 17,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        _titleLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");

        _closeButton = new XerIconButton
        {
            IconKind = XerIconKind.Close,
            IconSize = 18
        };
        SemanticProperties.SetDescription(_closeButton, "Close dialog");
        _closeButton.Clicked += (_, _) => Dismiss();

        var header = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            Padding = new Thickness(16, 8, 4, 8)
        };
        header.Add(_titleLabel, 0, 0);
        header.Add(_closeButton, 1, 0);

        var divider = new BoxView { HeightRequest = 1 };
        divider.SetDynamicResource(BoxView.ColorProperty, "BorderHairlineColor");

        _bodyHost = new ContentView();

        var scroller = new ScrollView
        {
            MaximumHeightRequest = 520,
            Content = _bodyHost
        };

        var rootStack = new VerticalStackLayout { Spacing = 0 };
        rootStack.Add(header);
        rootStack.Add(divider);
        rootStack.Add(scroller);

        _card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 12 },
            VerticalOptions = LayoutOptions.End,
            HorizontalOptions = LayoutOptions.Fill,
            MaximumWidthRequest = 480,
            Margin = new Thickness(12, 24, 12, 16),
            Padding = new Thickness(0, 0, 0, 8),
            Content = rootStack
        };
        _card.SetDynamicResource(BackgroundColorProperty, "BgCardColor");
        _card.SetDynamicResource(Border.StrokeProperty, "BorderStrongColor");
        // Absorb taps on the card so they don't bubble to backdrop dismiss.
        _card.GestureRecognizers.Add(new TapGestureRecognizer());

        Children.Add(_card);
    }

    public void ShowContent(string title, View body, Action? onDismissed = null, bool centerVertically = false)
    {
        _titleLabel.Text = title;
        _bodyHost.Content = body;
        _onDismissed = onDismissed;
        _card.VerticalOptions = centerVertically ? LayoutOptions.Center : LayoutOptions.End;
        IsVisible = true;
    }

    public bool DismissIfOpen()
    {
        if (!IsVisible)
            return false;
        Dismiss();
        return true;
    }

    public void Dismiss()
    {
        if (!IsVisible)
            return;
        IsVisible = false;
        _bodyHost.Content = null;
        var cb = _onDismissed;
        _onDismissed = null;
        cb?.Invoke();
    }

    public Task<string?> ShowSelectionAsync(string title, IReadOnlyList<string> options, string? selectedOption)
    {
        var tcs = new TaskCompletionSource<string?>();
        var stack = new VerticalStackLayout { Padding = new Thickness(8, 8), Spacing = 4 };

        foreach (var opt in options)
        {
            bool isSelected = string.Equals(opt, selectedOption, StringComparison.OrdinalIgnoreCase);

            var row = new Border
            {
                StrokeThickness = 1,
                StrokeShape = new RoundRectangle { CornerRadius = 8 },
                Padding = new Thickness(14, 12),
                MinimumHeightRequest = 48
            };
            row.SetDynamicResource(BackgroundColorProperty, isSelected ? "BgElevatedColor" : "BgCardColor");
            row.SetDynamicResource(Border.StrokeProperty, isSelected ? "BorderStrongColor" : "BorderHairlineColor");

            var grid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 12
            };

            var label = new Label
            {
                Text = opt,
                FontSize = 15,
                FontAttributes = isSelected ? FontAttributes.Bold : FontAttributes.None,
                VerticalOptions = LayoutOptions.Center,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            label.SetDynamicResource(Label.TextColorProperty, "TextPrimaryColor");
            grid.Add(label, 0, 0);

            if (isSelected)
            {
                var check = new XerIcon { Kind = XerIconKind.Check, IconSize = 16 };
                grid.Add(check, 1, 0);
            }

            row.Content = grid;
            var captured = opt;
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) =>
            {
                _onDismissed = null;
                Dismiss();
                tcs.TrySetResult(captured);
            };
            row.GestureRecognizers.Add(tap);
            SemanticProperties.SetDescription(row, opt);
            stack.Add(row);
        }

        ShowContent(title, stack, () => tcs.TrySetResult(null));
        return tcs.Task;
    }

    public Task<bool> ShowConfirmAsync(
        string title,
        string message,
        string confirmText,
        string cancelText = "Cancel",
        bool isDestructive = false)
    {
        var tcs = new TaskCompletionSource<bool>();
        var stack = new VerticalStackLayout { Padding = new Thickness(16, 12), Spacing = 16 };

        var msgLabel = new Label
        {
            Text = message,
            FontSize = 14,
            LineBreakMode = LineBreakMode.WordWrap
        };
        msgLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondaryColor");
        stack.Add(msgLabel);

        var actions = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 10
        };

        var cancelBtn = XerUi.CreateButton(cancelText, XerButtonVariant.Secondary);
        cancelBtn.Clicked += (_, _) =>
        {
            _onDismissed = null;
            Dismiss();
            tcs.TrySetResult(false);
        };

        var confirmBtn = XerUi.CreateButton(confirmText, isDestructive ? XerButtonVariant.Danger : XerButtonVariant.Primary);
        confirmBtn.Clicked += (_, _) =>
        {
            _onDismissed = null;
            Dismiss();
            tcs.TrySetResult(true);
        };

        actions.Add(cancelBtn, 0, 0);
        actions.Add(confirmBtn, 1, 0);
        stack.Add(actions);

        ShowContent(title, stack, () => tcs.TrySetResult(false), centerVertically: true);
        return tcs.Task;
    }

    public Task ShowAlertAsync(string title, string message, string okText = "OK")
    {
        var tcs = new TaskCompletionSource();
        var stack = new VerticalStackLayout { Padding = new Thickness(16, 12), Spacing = 16 };

        var msgLabel = new Label
        {
            Text = message,
            FontSize = 14,
            LineBreakMode = LineBreakMode.WordWrap
        };
        msgLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondaryColor");
        stack.Add(msgLabel);

        var okBtn = XerUi.CreateButton(okText, XerButtonVariant.Primary);
        okBtn.Clicked += (_, _) =>
        {
            _onDismissed = null;
            Dismiss();
            tcs.TrySetResult();
        };
        stack.Add(okBtn);

        ShowContent(title, stack, () => tcs.TrySetResult(), centerVertically: true);
        return tcs.Task;
    }

    public Task<string?> ShowPromptAsync(
        string title,
        string message,
        string confirmText = "Save",
        string cancelText = "Cancel",
        string? placeholder = null,
        string? initialValue = null,
        bool isPassword = false)
    {
        var tcs = new TaskCompletionSource<string?>();
        var stack = new VerticalStackLayout { Padding = new Thickness(16, 12), Spacing = 14 };

        var msgLabel = new Label
        {
            Text = message,
            FontSize = 13.5,
            LineBreakMode = LineBreakMode.WordWrap
        };
        msgLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondaryColor");
        stack.Add(msgLabel);

        var entry = new Entry
        {
            Placeholder = placeholder ?? string.Empty,
            Text = initialValue ?? string.Empty,
            IsPassword = isPassword,
            FontSize = 15,
            HeightRequest = 44,
            ReturnType = ReturnType.Done
        };
        var fieldBorder = XerUi.WrapInput(entry);
        stack.Add(fieldBorder);

        var actions = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 10
        };

        var cancelBtn = XerUi.CreateButton(cancelText, XerButtonVariant.Secondary);
        cancelBtn.Clicked += (_, _) =>
        {
            _onDismissed = null;
            Dismiss();
            tcs.TrySetResult(null);
        };

        void Submit()
        {
            var val = entry.Text;
            _onDismissed = null;
            Dismiss();
            tcs.TrySetResult(val);
        }

        var confirmBtn = XerUi.CreateButton(confirmText, XerButtonVariant.Primary);
        confirmBtn.Clicked += (_, _) => Submit();
        entry.Completed += (_, _) => Submit();

        actions.Add(cancelBtn, 0, 0);
        actions.Add(confirmBtn, 1, 0);
        stack.Add(actions);

        ShowContent(title, stack, () => tcs.TrySetResult(null), centerVertically: true);
        MainThread.BeginInvokeOnMainThread(() => entry.Focus());
        return tcs.Task;
    }
}
