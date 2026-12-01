using System;
using System.Collections.Generic;
using osu.Framework.Allocation;
using osu.Framework.Extensions;
using osu.Framework.Extensions.LocalisationExtensions;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Cursor;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Events;
using osu.Framework.Localisation;
using osu.Game.Graphics;
using osu.Game.Graphics.Sprites;
using osu.Game.Graphics.UserInterface;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Overlays;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
using osu.Game.Rulesets.BmsRuleset.Localisation;
using osuTK;
using osuTK.Graphics;

namespace osu.Game.Rulesets.BmsRuleset.UI.Settings;

internal sealed partial class BmsControllerBindingRow : Container, IFilterable
{
    private readonly FormControlBackground background = new();
    private readonly LocalisableString caption;
    internal readonly BmsAction BoundAction;
    internal readonly LocalisableString Binding;
    internal readonly BindingBadge Assign;
    internal readonly IconButton? ClearBinding;

    internal BmsControllerBindingRow(BmsAction action, LocalisableString binding, bool pending, bool sharedAxis,
                                    LocalisableString tooltip, Action assign, Action? clear)
    {
        BoundAction = action;
        Binding = binding;
        caption = action.GetLocalisableDescription();
        RelativeSizeAxes = Axes.X;
        AutoSizeAxes = Axes.Y;
        Padding = SettingsPanel.CONTENT_PADDING;

        var commands = new FillFlowContainer { AutoSizeAxes = Axes.Both, Direction = FillDirection.Horizontal };
        if (clear != null)
        {
            commands.Add(ClearBinding = new IconButton
            {
                Size = new Vector2(24),
                Icon = FontAwesome.Solid.Times,
                IconScale = new Vector2(0.6f),
                Alpha = 0.65f,
                TooltipText = sharedAxis ? BmsStrings.ControllerAnalogSharedBinding : BmsStrings.ControllerClearAction(caption),
                Action = clear,
            });
        }

        commands.Add(Assign = new BindingBadge(pending)
        {
            Text = (pending ? BmsStrings.ControllerWaiting : binding).ToUpper(),
            TooltipText = tooltip,
            Action = assign,
        });
        Assign.DisplayAlpha = clear != null || pending ? 1 : 0.4f;
        Children =
        [
            background,
            new GridContainer
            {
                RelativeSizeAxes = Axes.X,
                AutoSizeAxes = Axes.Y,
                Padding = new MarginPadding { Vertical = 5, Left = 9, Right = 5 },
                ColumnDimensions = [new(), new(GridSizeMode.Absolute, 9), new(GridSizeMode.AutoSize)],
                RowDimensions = [new(GridSizeMode.AutoSize)],
                Content = new[] { new Drawable?[] { new FormFieldCaption { Caption = caption, Margin = new MarginPadding { Vertical = 4 } }, null, commands } },
            },
        ];
    }

    protected override void LoadComplete()
    {
        base.LoadComplete();
        Assign.Enabled.BindValueChanged(_ => updateAppearance(), true);
    }

    protected override bool OnHover(HoverEvent e)
    {
        updateAppearance();
        return base.OnHover(e);
    }

    protected override void OnHoverLost(HoverLostEvent e)
    {
        base.OnHoverLost(e);
        updateAppearance();
    }

    private void updateAppearance() => background.VisualStyle = !Assign.Enabled.Value ? VisualStyle.Disabled
        : IsHovered ? VisualStyle.Hovered : VisualStyle.Normal;

    public IEnumerable<LocalisableString> FilterTerms => [caption, Binding];
    public bool MatchingFilter { set => this.FadeTo(value ? 1 : 0); }
    public bool FilteringActive { get; set; }

    internal sealed partial class BindingBadge : OsuButton, IHasTooltip
    {
        private readonly bool pending;
        [Resolved]
        private OverlayColourProvider colours { get; set; } = null!;

        public LocalisableString TooltipText { get; init; }
        internal float DisplayAlpha { set => SpriteText.Alpha = value; }

        internal BindingBadge(bool pending)
        {
            this.pending = pending;
            Size = new Vector2(100, 24);
            Content.CornerRadius = 3;
            Content.CornerExponent = 2.5f;
        }

        protected override SpriteText CreateText() => new TruncatingSpriteText
        {
            Anchor = Anchor.Centre,
            Origin = Anchor.Centre,
            MaxWidth = 89,
            Font = OsuFont.Style.Caption1.With(weight: FontWeight.SemiBold),
            Spacing = new Vector2(1, 0),
        };

        protected override void LoadComplete()
        {
            base.LoadComplete();
            updateAppearance();
            FinishTransforms(true);
        }

        protected override bool OnHover(HoverEvent e)
        {
            updateAppearance();
            return base.OnHover(e);
        }

        protected override void OnHoverLost(HoverLostEvent e)
        {
            base.OnHoverLost(e);
            updateAppearance();
        }

        private void updateAppearance()
        {
            Background.FadeColour(pending ? colours.Light3 : IsHovered ? colours.Light4 : colours.Background5, 120, Easing.OutQuint);
            SpriteText.FadeColour(pending || IsHovered ? Color4.Black : colours.Content1, 120, Easing.OutQuint);
        }
    }
}
