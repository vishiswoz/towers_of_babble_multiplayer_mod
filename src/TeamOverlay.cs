using System;
using System.Collections.Generic;
using System.Linq;
using SticksAndStones.Map;
using SticksAndStones.Meta;
using SticksAndStones.Sim;
using UnityEngine;

namespace SharedKingdom;

public sealed partial class Plugin
{
    static readonly Color ink = new Color32(20, 26, 36, 245);
    static readonly Color panelBorder = new Color32(72, 86, 108, 255);
    static readonly Color paper = new Color32(243, 237, 208, 255); // Native Cream
    static readonly Color muted = new Color32(174, 191, 203, 255);
    static readonly Color nativeOrange = new Color32(255, 142, 18, 255);
    static readonly Color nativeOrangePressed = new Color32(217, 117, 7, 255);
    static readonly Color nativeRed = new Color32(217, 46, 46, 255);
    static readonly Color slateBtn = new Color32(38, 52, 72, 255);
    static readonly Color slateBtnHover = new Color32(54, 74, 102, 255);
    static readonly float[] resultColumns = { 50, 55, 49, 49, 46, 92, 78 };

    static Color PlayerColor(int id) => id switch
    {
        1 => new Color32(255, 203, 94, 255),
        2 => new Color32(102, 207, 255, 255),
        3 => new Color32(255, 136, 166, 255),
        _ => new Color32(115, 229, 167, 255)
    };

    readonly Dictionary<int, Vector3> cursorMotion = new Dictionary<int, Vector3>();
    int dismissedResults;
    float teamScale = 1;
    Rect timerBounds, stripBounds, resultsBounds;
    GUIStyle teamText;
    Texture2D cursorIcon;

    Texture2D CursorIcon()
    {
        if (cursorIcon) return cursorIcon;
        cursorIcon = new Texture2D(16, 17, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
        var clear = new Color32(0, 0, 0, 0);
        var outline = new Color32(19, 26, 40, 246);
        var white = new Color32(255, 255, 255, 255);
        var pixels = new Color32[16 * 17];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = clear;

        // Texture2D y=0 is bottom; row=0 in GUI is top (y = 16 - row).
        for (int row = 0; row < 17; row++)
        {
            int py = 16 - row;
            int minX = Mathf.Max(0, Mathf.FloorToInt(row * 0.16f));
            int maxX = Mathf.Min(15, Mathf.CeilToInt(row < 12 ? row * 1.28f : 15f - (row - 12) * 2.9f));
            for (int x = minX; x <= maxX; x++)
            {
                bool edge = row <= 1 || row >= 16 || x == minX || x == maxX;
                pixels[py * 16 + x] = edge ? outline : white;
            }
        }
        cursorIcon.SetPixels32(pixels);
        cursorIcon.Apply();
        return cursorIcon;
    }

    static void Fill(Rect rect, Color color)
    {
        var saved = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = saved;
    }

    void TextAt(Rect rect, string value, int size, Color color, TextAnchor align = TextAnchor.MiddleLeft)
    {
        if (teamText == null)
            teamText = new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                clipping = TextClipping.Clip,
                richText = false,
                wordWrap = false,
                padding = new RectOffset(0, 0, 0, 0)
            };
        teamText.fontSize = size;
        teamText.alignment = align;
        teamText.normal.textColor = color;
        GUI.Label(rect, value, teamText);
    }

    static void Plate(Rect r, Color edge) => BorderedPlate(r, edge);

    static void BorderedPlate(Rect r, Color accent)
    {
        Fill(new Rect(r.x + 2, r.y + 3, r.width, r.height), new Color(0, 0, 0, .38f));
        Fill(new Rect(r.x - 1, r.y - 1, r.width + 2, r.height + 2), panelBorder);
        Fill(r, ink);
        Fill(new Rect(r.x, r.y, r.width, 3), accent);
    }

    bool ActionButton(Rect rect, string label, Color bg, Color hoverBg, Color textCol, int fontSize = 13)
    {
        bool hover = rect.Contains(Event.current.mousePosition);
        Fill(new Rect(rect.x - 1, rect.y - 1, rect.width + 2, rect.height + 2), new Color(0, 0, 0, .35f));
        Fill(rect, hover ? hoverBg : bg);
        TextAt(rect, label, fontSize, textCol, TextAnchor.MiddleCenter);
        return GUI.Button(rect, "", GUIStyle.none);
    }

    void DrawTeam(float width, float height, float scale)
    {
        timerBounds = default;
        stripBounds = default;
        resultsBounds = default;
        teamScale = scale;
        if (lan == null || !lan.Connected || lan.Room.Team == null) return;
        var team = lan.Room.Team;
        if (!team.Finished) dismissedResults = 0;
        if (team.Finished)
        {
            DrawResults(team, width, height);
            return;
        }
        if (!LevelContext.InLevel || lan.Room.Level == "" || LevelBuildIn.Blocking || EscapeMenu.Open) return;
        if (!visible && team.Title == "" && !ModalCoveringBoard() && Event.current.type == EventType.Repaint && Camera.main && MapGrid.Active != null)
            DrawMarkers(team, Camera.main, MapGrid.Active, width, height, scale);
        if (!visible)
            DrawTeamStrip(width);

        float topY = !visible ? 44 : 10;
        if (lan.Room.Prep && team.WaveTimer > 0)
        {
            DrawWaveTimer(team, width, topY);
            topY += 100;
        }
        bool slotActive = (lan.Hosting && game && GameBindings.GcQuestClaim(game) != null) ||
                          (Guest && lastFrame?.Choice == "Bonus modifier slot");
        if (slotActive)
        {
            DrawSlotBanner(width, topY);
            topY += 44;
        }
        DrawToasts(width, topY);
    }

    void DrawTeamStrip(float width)
    {
        var seats = lan.Room.Seats.OrderBy(s => s.Key).ToArray();
        float chipW = 46;
        float w = 14 + seats.Length * chipW + 84;
        float x = (width - w) / 2f, y = 8;
        stripBounds = new Rect(x, y, w, 30);
        BorderedPlate(stripBounds, PlayerColor(lan.Me));
        float cx = x + 8;
        for (int i = 0; i < seats.Length; i++)
        {
            int id = seats[i].Key;
            var seat = seats[i].Value;
            Color col = seat.Connected ? PlayerColor(id) : muted;
            string mark = !seat.Connected ? "○" : seat.Ready ? " ✓" : "";
            var chip = new Rect(cx, y + 6, chipW - 4, 20);
            Fill(chip, new Color(col.r, col.g, col.b, id == lan.Me ? .24f : .10f));
            TextAt(chip, $"P{id}{mark}", 12, col, TextAnchor.MiddleCenter);
            cx += chipW;
        }
        if (ActionButton(new Rect(x + w - 80, y + 5, 72, 21), "Room (F8)", slateBtn, slateBtnHover, paper, 11))
            visible = true;
    }

    void DrawSlotBanner(float width, float y)
    {
        float w = 480, h = 36;
        float x = (width - w) / 2f;
        var rect = new Rect(x, y, w, h);
        BorderedPlate(rect, nativeOrange);
        TextAt(new Rect(x + 12, y + 4, w - 24, h - 6),
            "Bonus Modifier Slot Ready — Click any eligible tower to grant +1 slot",
            13, paper, TextAnchor.MiddleCenter);
    }

    void DrawToasts(float width, float y)
    {
        float now = Time.unscaledTime;
        toasts.RemoveAll(t => now >= t.until);
        for (int i = toasts.Count - 1; i >= 0; i--)
        {
            var (text, until) = toasts[i];
            float alpha = Mathf.Clamp01((until - now) * 2f);
            float w = Mathf.Clamp(text.Length * 8.2f + 36f, 250f, 500f);
            var rect = new Rect((width - w) / 2f, y, w, 30);
            var saved = GUI.color;
            GUI.color = new Color(1, 1, 1, alpha);
            BorderedPlate(rect, PlayerColor(lan.Me));
            TextAt(new Rect(rect.x + 12, rect.y + 3, rect.width - 24, 25), text, 13, paper, TextAnchor.MiddleCenter);
            GUI.color = saved;
            y += 35;
        }
    }

    void DrawWaveTimer(TeamPlay team, float width, float y)
    {
        float w = 400, h = 92;
        float x = (width - w) / 2f;
        Color accent = team.WaveTimer <= 5 ? nativeRed : nativeOrange;
        timerBounds = new Rect(x, y, w, h);
        BorderedPlate(timerBounds, accent);

        string starter = team.WaveTimerBy > 0 ? $" (started by P{team.WaveTimerBy})" : "";
        TextAt(new Rect(x + 14, y + 6, w - 28, 24), $"Wave starting in {team.WaveTimer}s{starter}", 15, accent, TextAnchor.MiddleCenter);

        var connected = lan.Room.Seats.Where(s => s.Value.Connected).OrderBy(s => s.Key).ToArray();
        float slotW = (w - 28) / Math.Max(1, connected.Length);
        for (int i = 0; i < connected.Length; i++)
        {
            int id = connected[i].Key;
            bool ready = connected[i].Value.Ready;
            TextAt(new Rect(x + 14 + i * slotW, y + 32, slotW, 20),
                $"P{id} {(ready ? "Ready" : "Waiting")}", 12, ready ? PlayerColor(id) : muted, TextAnchor.MiddleCenter);
        }

        bool amReady = lan.Room.Seats.TryGetValue(lan.Me, out var mine) && mine.Ready;
        if (!amReady)
        {
            if (ActionButton(new Rect(x + 16, y + 56, 176, 26), "Ready now", nativeOrangePressed, nativeOrange, ink, 13))
            {
                if (lan.Hosting) lan.Room.Seats[1].Ready = true;
                else lan.Command("+");
            }
            if (ActionButton(new Rect(x + 208, y + 56, 176, 26), "Cancel timer", new Color32(128, 36, 36, 255), nativeRed, paper, 13))
                lan.CancelWave(team.Run, lan.Room.Wave, team.WaveTimerId);
        }
        else
        {
            if (ActionButton(new Rect(x + 95, y + 56, 210, 26), "Cancel wave timer", new Color32(128, 36, 36, 255), nativeRed, paper, 13))
                lan.CancelWave(team.Run, lan.Room.Wave, team.WaveTimerId);
        }
    }

    bool ModalCoveringBoard()
    {
        if (Relics.DraftOpen && !RelicDraftUI.Peeking) return true;
        if (LettersUpgradesUI.IsOpen || ConfirmDialogueUI.IsOpen ||
            FirstTimeExperienceUI.BasicsOpen || WaveManager.DangerConfirmOpen) return true;
        if ((EndLevelPopUpUI.Visible || (waves && waves.GameOver)) && !EndLevelPopUpUI.Peeking) return true;
        if (!game) return false;
        if (game.HintOpen) return true;
        if (game.LetterDraftOpen && !LetterDraftUI.Peeking) return true;
        if (GameBindings.GcCardOpen(game) && !game.LetterDraftOpen) return true;
        if ((game.QuestChoiceOpen || game.QuestCardsOpen) && !QuestCompleteUI.Peeking) return true;
        return false;
    }

    bool BadgeBlockedByHud(TeamPlay team, Vector2 guiPoint, float width, float height, float scale)
    {
        if (!visible && new Rect((width - 300) / 2f, 6, 300, 34).Contains(guiPoint)) return true;
        if (lan.Room.Prep && team.WaveTimer > 0 &&
            new Rect((width - 404) / 2f, !visible ? 42 : 8, 404, 96).Contains(guiPoint)) return true;
        var screen = new Vector2(guiPoint.x * scale, (height - guiPoint.y) * scale);
        if (GameBindings.GcInBottomUiBand(screen) || EscapeMenu.DictHudBlocksScreenPoint(screen) ||
            LettersUpgradesUI.BlocksScreenPoint(screen)) return true;
        if (!game) return false;
        var chrome = GameBindings.GcActionChrome(game);
        if (chrome != null && chrome.BlocksScreenPoint(screen)) return true;
        var rel = GameBindings.GcUiRelics(game);
        if (rel != null && rel.BlocksScreenPoint(screen)) return true;
        var q = GameBindings.GcUiQuests(game);
        if (q != null && q.BlocksScreenPoint(screen)) return true;
        var rack = GameBindings.GcUiRack(game);
        if (rack != null && rack.BlocksScreenPoint(screen)) return true;
        return false;
    }

    void DrawMarkers(TeamPlay team, Camera camera, MapGrid grid, float width, float height, float scale)
    {
        Vector2 Project(Vector3 pos)
        {
            var p = camera.WorldToScreenPoint(pos);
            return new Vector2(p.x / scale, height - p.y / scale);
        }
        float cell = Mathf.Abs(Project(Vector3.right * grid.cellSize).x - Project(Vector3.zero).x);
        foreach (var t in Building.All)
        {
            if (!t || t.IsCivilian || t.Base == null) continue;
            int id = owners.TryGetValue(t, out int player) ? player : 1;
            var p = Project(t.transform.position);
            float half = cell * t.FootSize * .5f;
            if (p.x < 0 || p.y < 0 || p.x > width || p.y > height) continue;
            float side = Mathf.Clamp(half * .85f, 10, 16);
            var tag = new Rect(Mathf.Round(p.x - half), Mathf.Round(p.y - half), side, side);
            if (BadgeBlockedByHud(team, tag.center, width, height, scale)) continue;
            Fill(new Rect(tag.x - 1, tag.y - 1, side + 2, side + 2), ink);
            Fill(tag, PlayerColor(id));
            TextAt(tag, id.ToString(), (int)side - 1, ink, TextAnchor.MiddleCenter);
        }
        var icon = CursorIcon();
        for (int id = 1; id <= Room.MaxPlayers; id++)
        {
            if (id == lan.Me || !team.Pointers.TryGetValue(id, out var cursor) || !cursor.Fresh ||
                !lan.Room.Seats.TryGetValue(id, out var seat) || !seat.Connected)
            { cursorMotion.Remove(id); continue; }
            var world = new Vector3(grid.origin.x + grid.cellSize * cursor.X / 64f, grid.origin.y + grid.cellSize * cursor.Y / 64f, 0);
            if (!cursorMotion.TryGetValue(id, out var from) || (from - world).sqrMagnitude > 25) from = world;
            var smooth = cursor.Preview != "" ? world : Vector3.Lerp(from, world, 1 - Mathf.Exp(-26 * Time.unscaledDeltaTime));
            cursorMotion[id] = smooth;
            Vector2 p = Project(smooth);
            if (p.x < 0 || p.y < 0 || p.x > width || p.y > height) continue;
            Color color = PlayerColor(id);
            string label = "P" + id;
            if (lan.Room.Prep && cursor.Preview != "")
            {
                label += (cursor.Size == 0 ? "  + " : "  ") + cursor.Preview.ToUpperInvariant();
                int size = cursor.Size;
                Vector2Int anchor;
                if (size == 0)
                {
                    var target = Building.All.Find(b => b && !b.IsCivilian && b.ContainsWorld(world));
                    anchor = target ? target.Anchor : grid.WorldToCell(world);
                    size = target ? target.FootSize : 1;
                }
                else anchor = grid.AnchorFor(world, size);
                if (grid.FootprintInBounds(anchor, size))
                {
                    var c = Project(grid.FootprintCenter(anchor, size));
                    float w = size * cell;
                    var rect = new Rect(c.x - w / 2, c.y - w / 2, w, w);
                    Fill(rect, new Color(color.r, color.g, color.b, .23f));
                    Fill(new Rect(rect.x, rect.y, w, 2), color);
                    Fill(new Rect(rect.x, rect.yMax - 2, w, 2), color);
                    Fill(new Rect(rect.x, rect.y, 2, w), color);
                    Fill(new Rect(rect.xMax - 2, rect.y, 2, w), color);
                }
            }
            var saved = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(new Rect(p.x, p.y, 16, 17), icon);
            GUI.color = saved;
            float len = 14 + label.Length * 9f;
            float offset = cursor.Preview == "" ? 16 : Mathf.Max(18, cell * 1.6f);
            float bx = p.x + offset + len < width ? p.x + offset : p.x - len - offset;
            var badge = new Rect(Mathf.Max(0, bx), Mathf.Clamp(p.y + 10, 0, height - 21), len, 21);
            Fill(badge, ink);
            TextAt(badge, label, 12, color, TextAnchor.MiddleCenter);
        }
    }

    void DrawResults(TeamPlay team, float width, float height)
    {
        float x = width - 468, y = 60;
        if (dismissedResults == team.Run)
        {
            var toggle = new Rect(width - 182, y, 164, 32);
            resultsBounds = toggle;
            if (ActionButton(toggle, "Team results", slateBtn, slateBtnHover, paper, 13)) dismissedResults = 0;
            return;
        }
        float h = 203 + team.Stats.Count * 37;
        y = Mathf.Clamp(y, 6, Mathf.Max(6, height - h - 8));
        Color accent = team.Won || team.Endless ? PlayerColor(1) : PlayerColor(3);
        resultsBounds = new Rect(x, y, 450, h);
        BorderedPlate(resultsBounds, accent);
        TextAt(new Rect(x + 16, y + 12, 350, 28), team.Level + "   /   " + (team.Endless ? "Endless complete" : team.Won ? "Victory" : "Defeat"), 20, accent);
        if (ActionButton(new Rect(x + 377, y + 11, 58, 26), "Hide", slateBtn, slateBtnHover, paper, 12)) dismissedResults = team.Run;
        TextAt(new Rect(x + 17, y + 43, 420, 22), $"{team.Wave} waves cleared     {team.Score:N0} rank points", 14, paper);
        TextAt(new Rect(x + 17, y + 70, 422, 20), $"Earned    {team.Wood:N0} wood    {team.Ore:N0} ore    {team.Crystal:N0} crystal", 12, muted);
        float top = y + 93;
        void Row(float at, int id, params string[] values)
        {
            float left = x + 14;
            if (id > 0) Fill(new Rect(left, at, 419, 32), new Color(1, 1, 1, .055f));
            for (int i = 0; i < values.Length; i++)
            {
                TextAt(new Rect(left, at, resultColumns[i], 32), values[i], id == 0 ? 11 : 13,
                    id == 0 ? muted : i == 0 ? PlayerColor(id) : paper, TextAnchor.MiddleCenter);
                left += resultColumns[i];
            }
        }
        Row(top, 0, "Seat", "Words", "Clears", "Built", "Mods", "Damage", "Healing");
        top += 32;
        foreach (var pair in team.Stats.OrderBy(s => s.Key))
        {
            var s = pair.Value;
            Row(top, pair.Key, "P" + pair.Key, s.Words.ToString(), s.Clears.ToString(), s.Builds.ToString(),
                s.Mods.ToString(), s.Damage.ToString("N0"), s.Healing.ToString("N0"));
            top += 37;
        }
        var longest = team.Stats.OrderByDescending(p => p.Value.Longest.Length).ThenBy(p => p.Key).FirstOrDefault();
        if (longest.Value?.Longest.Length > 0)
            TextAt(new Rect(x + 17, top + 3, 410, 23), "Longest word    P" + longest.Key + "   " + longest.Value.Longest, 14, PlayerColor(longest.Key));
        TextAt(new Rect(x + 17, top + 30, 418, 24), $"Team damage   {team.Stats.Values.Sum(s => s.Damage):N0}       Rack clears   {team.Stats.Values.Sum(s => s.Clears)}", 13, paper);
    }
}
