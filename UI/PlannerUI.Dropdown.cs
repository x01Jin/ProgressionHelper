using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.ID;
using ProgressionHelper.Core;

namespace ProgressionHelper.UI;

public sealed partial class PlannerUIState
{
    private string _openDropdownId = "";
    private Rectangle _dropdownAnchor;
    private string[] _dropdownOptions = Array.Empty<string>();
    private int _dropdownSelectedIdx = 0;
    private Action<int> _dropdownOnSelect;
    private float _dropdownScroll = 0f;
    private bool _dropdownOpenedThisFrame = false;

    public bool HasOpenDropdown => !string.IsNullOrEmpty(_openDropdownId);

    private void CloseDropdown()
    {
        _openDropdownId = "";
        _dropdownOptions = Array.Empty<string>();
        _dropdownOnSelect = null;
        _dropdownScroll = 0f;
    }

    private Rectangle GetDropdownPopupRect()
    {
        const int rowH = 26;
        const int maxVisible = 10;
        int visibleRows = Math.Min(_dropdownOptions.Length, maxVisible);
        int h = visibleRows * rowH + 8;
        int w = Math.Max(_dropdownAnchor.Width, 152);
        int x = Math.Clamp(_dropdownAnchor.X, 8, Math.Max(8, Main.screenWidth - w - 8));
        int y = _dropdownAnchor.Bottom + 2;
        if (y + h > Main.screenHeight - 8)
            y = Math.Max(8, _dropdownAnchor.Y - h - 2);
        return new Rectangle(x, y, w, h);
    }

    private void DrawDropdownTrigger(
        SpriteBatch sb, Rectangle rect, string id, string label, Color accent,
        PlannerThemePalette pal, Point mouse, bool leftClick, bool rightClick,
        string[] options, int selectedIdx, Action<int> onSelect, Action onRightReset = null)
    {
        bool isOpen = _openDropdownId == id;
        bool hover = rect.Contains(mouse) && (!HasOpenDropdown || isOpen);
        Color bg = isOpen ? Blend(pal.CardBg, accent, 0.26f)
            : hover ? Blend(pal.CardBg, accent, 0.18f) : pal.CardBg;
        Color bdr = isOpen ? pal.Accent : (hover ? accent : pal.Border);
        DrawFramedBox(sb, rect, bg, bdr, useSlotFrame: false);

        // Text left-aligned with right-side chevron indicator
        int textMaxChars = Math.Max(6, (rect.Width - 26) / 7);
        DrawCleanText(sb, Truncate(label, textMaxChars), new Vector2(rect.X + 8, rect.Y + (rect.Height - 16) / 2f),
            isOpen || hover ? Color.White : accent, 0.78f);
        DrawCleanText(sb, isOpen ? "^" : "v", new Vector2(rect.Right - 15, rect.Y + (rect.Height - 16) / 2f),
            isOpen ? pal.Accent : pal.Muted, 0.76f);

        if (hover && leftClick)
        {
            SoundEngine.PlaySound(SoundID.MenuTick);
            if (isOpen)
            {
                CloseDropdown();
            }
            else
            {
                _openDropdownId = id;
                _dropdownAnchor = rect;
                _dropdownOptions = options ?? Array.Empty<string>();
                _dropdownSelectedIdx = selectedIdx;
                _dropdownOnSelect = onSelect;
                _dropdownScroll = 0f;
                _dropdownOpenedThisFrame = true;
            }
        }
        else if (hover && rightClick && onRightReset != null)
        {
            CloseDropdown();
            onRightReset();
            SoundEngine.PlaySound(SoundID.MenuTick);
        }
    }

    private void DrawActiveDropdownOverlay(SpriteBatch sb, PlannerThemePalette pal, Point mouse, bool leftClick, int scrollDelta)
    {
        if (!HasOpenDropdown || _dropdownOptions == null || _dropdownOptions.Length == 0)
            return;

        Rectangle popup = GetDropdownPopupRect();
        const int rowH = 26;
        int contentH = _dropdownOptions.Length * rowH;
        int innerH = popup.Height - 8;
        float maxScroll = Math.Max(0f, contentH - innerH);

        if (scrollDelta != 0 && popup.Contains(mouse))
        {
            float step = scrollDelta > 0 ? -rowH * 2f : rowH * 2f;
            _dropdownScroll = Math.Clamp(_dropdownScroll + step, 0f, maxScroll);
        }
        else
        {
            _dropdownScroll = Math.Clamp(_dropdownScroll, 0f, maxScroll);
        }

        // Drop shadow + solid dark high-contrast popup container
        DrawSolidRect(sb, new Rectangle(popup.X + 3, popup.Y + 3, popup.Width, popup.Height), new Color(0, 0, 0, 175));
        DrawFramedBox(sb, popup, pal.BgDark, pal.Accent, useSlotFrame: false);

        bool hasScroll = maxScroll > 1f;
        Rectangle listRect = new(popup.X + 4, popup.Y + 4, popup.Width - (hasScroll ? 14 : 8), innerH);
        Rectangle sbTrack = new(listRect.Right + 2, listRect.Y, 6, listRect.Height);

        int pickedIndex = -1;

        WithClip(sb, listRect, () =>
        {
            int y = listRect.Y - (int)_dropdownScroll;
            for (int i = 0; i < _dropdownOptions.Length; i++)
            {
                Rectangle row = new(listRect.X, y, listRect.Width, rowH - 2);
                if (row.Bottom >= listRect.Y && row.Y <= listRect.Bottom)
                {
                    bool sel = i == _dropdownSelectedIdx;
                    bool hover = row.Contains(mouse) && listRect.Contains(mouse);
                    if (sel || hover)
                    {
                        Color rBg = hover ? Blend(pal.CardBg, pal.Accent, 0.28f) : Blend(pal.CardBg, pal.Secondary, 0.24f);
                        DrawSolidRect(sb, row, rBg);
                    }

                    if (sel)
                        PlannerAssets.DrawIcon(sb, PlannerIconId.Check, new Rectangle(row.X + 5, row.Y + 5, 13, 13), pal.Accent);

                    int textX = row.X + (sel ? 22 : 10);
                    int maxCh = Math.Max(8, (row.Right - textX - 6) / 7);
                    DrawCleanText(sb, Truncate(_dropdownOptions[i], maxCh), new Vector2(textX, row.Y + 4),
                        sel ? pal.Accent : (hover ? Color.White : new Color(228, 234, 246)), 0.78f);

                    if (hover && leftClick && !_dropdownOpenedThisFrame)
                        pickedIndex = i;
                }
                y += rowH;
            }
        });

        if (hasScroll)
            DrawScrollbar(sb, sbTrack, _dropdownScroll, contentH, innerH, pal);

        if (pickedIndex >= 0)
        {
            Action<int> cb = _dropdownOnSelect;
            CloseDropdown();
            SoundEngine.PlaySound(SoundID.MenuTick);
            cb?.Invoke(pickedIndex);
        }
        else if (leftClick && !_dropdownOpenedThisFrame && !popup.Contains(mouse) && !_dropdownAnchor.Contains(mouse))
        {
            CloseDropdown();
        }
    }
}
