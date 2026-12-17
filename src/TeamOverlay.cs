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
    static readonly Color ink = new Color32(19, 26, 40, 246);
    static readonly Color paper = new Color32(247, 243, 225, 255);
    static readonly Color muted = new Color32(174, 191, 203, 255);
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
    Rect voteBounds, resultsBounds;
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

    static void Plate(Rect r, Color edge)
    {
        Fill(new Rect(r.x + 2, r.y + 3, r.width, r.height), new Color(0, 0, 0, .32f));
        Fill(r, ink);
        Fill(new Rect(r.x, r.y, r.width, 3), edge);
    }

    void DrawTeam(float width, float height, float scale)
    {
        voteBounds = default;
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
        if (!visible && (team.Title == "" || team.PurchasePoll) && Event.current.type == EventType.Repaint && Camera.main && MapGrid.Active != null)
            DrawMarkers(team, Camera.main, MapGrid.Active, width, height, scale);
        bool showPoll = team.Choices.Length > 0 && (!team.PurchasePoll || visible || team.Votes.Count > 0);
        if (showPoll)
            DrawVote(team, width, height);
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

    void DrawVote(TeamPlay team, float width, float height)
    {
        var connectedIds = lan.Room.Seats.Where(s => s.Value.Connected).Select(s => s.Key);
        team.ResolveVote(connectedIds, out _, out bool tied);
        bool showTieBreak = lan.Hosting && tied && !team.PurchasePoll;
        float h = (showTieBreak ? 114 : 82) + team.Choices.Length * 36;
        float x = width - 324;
        float y = Mathf.Max(8, Mathf.Min(112, height - h - 8));
        Color mine = PlayerColor(lan.Me);
        voteBounds = new Rect(x, y, 306, h);
        Plate(voteBounds, mine);
        TextAt(new Rect(x + 14, y + 7, 275, 25), team.Title + "   /   Team vote", 16, paper);
        TextAt(new Rect(x + 14, y + 32, 286, 18),
            tied ? "Tied! Change vote to break tie." : "Vote together — majority decides.",
            12, tied ? PlayerColor(1) : muted);
        team.Votes.TryGetValue(lan.Me, out int selected);
        for (int i = 0; i < team.Choices.Length; i++)
        {
            int option = i + 1;
            var row = new Rect(x + 10, y + 54 + i * 36, 286, 32);
            bool active = option == selected;
            Fill(row, active ? new Color(mine.r, mine.g, mine.b, .20f) :
                new Color(1, 1, 1, row.Contains(Event.current.mousePosition) ? .15f : .06f));
            if (active) Fill(new Rect(row.x, row.y, 3, row.height), mine);
            int voters = 0;
            for (int id = 1; id <= Room.MaxPlayers; id++)
                if (team.Votes.TryGetValue(id, out int vote) && vote == option)
                {
                    var stamp = new Rect(row.xMax - 22 - 19 * voters++, row.y + 7, 17, 18);
                    Fill(stamp, PlayerColor(id));
                    TextAt(stamp, id.ToString(), 12, ink, TextAnchor.MiddleCenter);
                }
            string label = team.Choices[i];
            TextAt(new Rect(row.x + 9, row.y, 270 - 19 * voters, 32), label, label.Length > 25 ? 11 : 13, active ? mine : paper);
            if (GUI.Button(row, "", GUIStyle.none)) lan.Vote(active ? 0 : option);
        }
        if (showTieBreak)
        {
            bool hostVoted = team.Votes.TryGetValue(1, out int hostOption) && hostOption > 0;
            GUI.enabled = hostVoted;
            if (GUI.Button(new Rect(x + 10, y + h - 52, 286, 26), hostVoted ? "Break tie (pick host vote)" : "Vote to break tie"))
                ExecuteTeamChoice(team, hostOption);
            GUI.enabled = true;
        }
        TextAt(new Rect(x + 14, y + h - 21, 280, 18), "P" + lan.Me + "   ·   Select again to withdraw", 11, mine);
    }

    void DrawResults(TeamPlay team, float width, float height)
    {
        float x = width - 468, y = 60;
        if (dismissedResults == team.Run)
        {
            var toggle = new Rect(width - 182, y, 164, 32);
            resultsBounds = toggle;
            if (GUI.Button(toggle, "Team results")) dismissedResults = 0;
            return;
        }
        float h = 203 + team.Stats.Count * 37;
        y = Mathf.Clamp(y, 6, Mathf.Max(6, height - h - 8));
        Color accent = team.Won || team.Endless ? PlayerColor(1) : PlayerColor(3);
        resultsBounds = new Rect(x, y, 450, h);
        Plate(resultsBounds, accent);
        TextAt(new Rect(x + 16, y + 12, 350, 28), team.Level + "   /   " + (team.Endless ? "Endless complete" : team.Won ? "Victory" : "Defeat"), 20, accent);
        if (GUI.Button(new Rect(x + 377, y + 11, 58, 26), "Hide")) dismissedResults = team.Run;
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
