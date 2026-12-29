// Copyright 2026 ZiYueCommentary
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using CCB.Internal;
using CbmrWebAdmin.Shared;

namespace CbmrWebAdmin.ServerBinding;

internal sealed class VotePanel(Player player, GameVoteRecord vote)
{
    private const int RightInset = 12;
    private readonly List<GUIElement> _elements = [];
    private int _width;
    private int _height;
    private int _left;
    private float _barWidth;
    private GUIElement _countdown;
    private GUIElement _counts;
    private GUIElement _yesBar;
    private GUIElement _noBar;
    private GUIElement _instructions;
    private GUIElement _pollHint;
    private string? _lastCountdown;
    private string? _lastCounts;
    private string? _lastInstructions;
    private string? _lastPollHint;
    private (float Yes, float No)? _lastBars;

    public Player Player { get; } = player;
    public GameVoteRecord Vote { get; set; } = vote;
    public DateTime? HideAtUtc { get; set; }
    public bool FinishedRendered { get; set; }

    public void Render(string title, string subtitle, string countdown, string counts, float yes, float no,
        string instructions, string pollHint, string publicBallotsHint)
    {
        Player.GetScreenSize(out int width, out int height);
        if (width <= 0 || height <= 0) return;
        if (_elements.Count == 0 || width != _width || height != _height)
        {
            Remove();
            (_width, _height) = (width, height);
            int panelWidth = Math.Min(460, width / 2 - 12);
            if (panelWidth < 160) return;
            _left = width - panelWidth - RightInset;
            _barWidth = panelWidth - 24;
            int columns = panelWidth / 10;
            int panelHeight = publicBallotsHint.Length == 0 ? 151 : 171;
            Rect(_left, 18, panelWidth, panelHeight, (185, 145, 60));
            Rect(_left + 1, 19, panelWidth - 2, panelHeight - 2, (22, 24, 27), .93f);
            Text(Clip(title, columns), _left + 12, 26);
            _countdown = Text("", _left + 12, 46, (252, 195, 65));
            Text(Clip(subtitle, columns), _left + 12, 66);
            Rect(_left + 12, 89, _barWidth, 8, (76, 80, 84));
            _yesBar = Rect(_left + 12, 89, _barWidth, 8, (50, 150, 86));
            _noBar = Rect(_left + 12, 89, _barWidth, 8, (193, 59, 50));
            _counts = Text("", _left + 12, 101);
            _instructions = Text("", _left + 12, 123, (210, 218, 226));
            _pollHint = Text("", _left + 12, 143, (210, 218, 226));
            if (publicBallotsHint.Length != 0) Text(Clip(publicBallotsHint, columns), _left + 12, 163, (252, 195, 65));
        }
        int barChars = Math.Max(1, (int)_barWidth / 8);
        UpdateText(_countdown, countdown, ref _lastCountdown);
        UpdateText(_counts, Clip(counts, barChars), ref _lastCounts);
        UpdateText(_instructions, Clip(instructions, barChars), ref _lastInstructions);
        UpdateText(_pollHint, Clip(pollHint, barChars), ref _lastPollHint);
        if (_lastBars != (yes, no))
        {
            SetBar(_yesBar, 0, yes);
            SetBar(_noBar, yes, no);
            _lastBars = (yes, no);
        }
    }

    private void SetBar(GUIElement bar, float offset, float size)
    {
        if (size <= 0)
        {
            bar.Hide();
            return;
        }
        bar.SetPosition((_left + 12 + offset * _barWidth) / _width, 89f / _height);
        bar.SetScale(size * _barWidth / _width, 8f / _height);
        bar.Show();
    }

    private static void UpdateText(GUIElement element, string text, ref string? previous)
    {
        if (text == previous) return;
        element.SetText(text);
        previous = text;
    }

    private GUIElement Rect(float x, float y, float width, float height, (int R, int G, int B) color, float opacity = 1)
    {
        var element = GlobalProperties.Graphics.CreateRect(Player, x / _width, y / _height, width / _width, height / _height);
        _elements.Add(element);
        element.SetSelectable(false);
        element.SetColor(color.R, color.G, color.B);
        if (opacity < 1) element.SetOpacity(opacity, 0);
        return element;
    }

    private GUIElement Text(string text, float x, float y, (int R, int G, int B)? color = null)
    {
        var element = GlobalProperties.Graphics.CreateText(Player, 0, text, x / _width, y / _height);
        _elements.Add(element);
        element.SetSelectable(false);
        var rgb = color ?? (255, 255, 255);
        element.SetColor(rgb.R, rgb.G, rgb.B);
        return element;
    }

    private static string Clip(string text, int chars)
    {
        text = text.ReplaceLineEndings(" ").Replace('\t', ' ');
        if (text.Length <= chars) return text;
        int end = Math.Max(0, chars - 1);
        if (end > 0 && char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end] + "…";
    }

    public void Remove()
    {
        foreach (var element in _elements)
            if (element != GUIElement.Null) element.Remove();
        _elements.Clear();
        _lastCountdown = _lastCounts = _lastInstructions = _lastPollHint = null;
        _lastBars = null;
    }
}
