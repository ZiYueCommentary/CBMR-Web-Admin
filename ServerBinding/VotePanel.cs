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
using CbmrWebAdmin.ServerBinding.Data;

namespace CbmrWebAdmin.ServerBinding;

internal sealed class VotePanel(Player player, GameVote vote)
{
    private readonly List<GUIElement> _elements = [];
    private int _width;
    private int _height;
    private int _left;
    private float _barWidth;
    private GUIElement _countdown;
    private GUIElement _counts;
    private GUIElement _yesBar;
    private GUIElement _noBar;
    private GUIElement _yesButton;
    private GUIElement _noButton;
    private GUIElement _nextButton;
    private GUIElement _nextLabel;

    public Player Player { get; } = player;
    public GameVote Vote { get; } = vote;
    public DateTime? HideAtUtc { get; set; }

    public bool? GetChoice(GUIElement element) =>
        element == GUIElement.Null ? null : element == _yesButton ? true : element == _noButton ? false : null;

    public bool IsNext(GUIElement element) => element != GUIElement.Null && element == _nextButton;

    public void Render(string title, string subtitle, string countdown, string counts, float yes, float no,
        bool canVote, string yesLabel, string noLabel, string? nextLabel, bool ended)
    {
        Player.GetScreenSize(out int width, out int height);
        if (width <= 0 || height <= 0) return;
        if (_elements.Count == 0 || width != _width || height != _height)
        {
            Remove();
            (_width, _height) = (width, height);
            int panelWidth = Math.Min(460, width / 2 - 12);
            if (panelWidth < 160) return;
            _left = width - panelWidth - 12;
            _barWidth = panelWidth - 24;
            int columns = panelWidth / 10;
            Rect(_left, 18, panelWidth, 151, (185, 145, 60));
            Rect(_left + 1, 19, panelWidth - 2, 149, (22, 24, 27), .93f);
            Text(Clip(title, columns), _left + 12, 26);
            _countdown = Text("", _left + 12, 46, (252, 195, 65));
            Text(Clip(subtitle, columns), _left + 12, 66);
            Rect(_left + 12, 89, _barWidth, 8, (76, 80, 84));
            _yesBar = Rect(_left + 12, 89, _barWidth, 8, (50, 150, 86));
            _noBar = Rect(_left + 12, 89, _barWidth, 8, (193, 59, 50));
            _counts = Text("", _left + 12, 101);
            float buttonWidth = (_barWidth - 16) / 3;
            _yesButton = Rect(_left + 12, 128, buttonWidth, 29, (50, 150, 86));
            Text(Clip(yesLabel, (int)buttonWidth / 9), _left + 19, 134);
            _noButton = Rect(_left + 20 + buttonWidth, 128, buttonWidth, 29, (193, 59, 50));
            Text(Clip(noLabel, (int)buttonWidth / 9), _left + 27 + buttonWidth, 134);
            _nextButton = Rect(_left + 28 + buttonWidth * 2, 128, buttonWidth, 29, (71, 77, 86));
            _nextLabel = Text("", _left + 35 + buttonWidth * 2, 134);
        }
        _countdown.SetText(countdown);
        _counts.SetText(Clip(counts, (int)_barWidth / 8));
        SetBar(_yesBar, 0, yes);
        SetBar(_noBar, yes, no);
        SetButton(_yesButton, canVote, (50, 150, 86));
        SetButton(_noButton, canVote, (193, 59, 50));
        if (nextLabel is not null && !ended)
        {
            _nextLabel.SetText(Clip(nextLabel, (int)(_barWidth - 16) / 27));
            _nextLabel.Show();
            _nextButton.Show();
            _nextButton.SetSelectable(true);
        }
        else
        {
            _nextButton.SetSelectable(false);
            _nextButton.Hide();
            _nextLabel.Hide();
        }
    }

    private void SetBar(GUIElement bar, float offset, float size)
    {
        if (size <= 0)
        {
            bar.Hide();
            return;
        }
        bar.SetPosition(_left + 12 + offset * _barWidth, 89);
        bar.SetScale(size * _barWidth, 8);
        bar.Show();
    }

    private static void SetButton(GUIElement button, bool enabled, (int R, int G, int B) color)
    {
        button.SetSelectable(enabled);
        if (!enabled) color = (80, 83, 87);
        button.SetColor(color.R, color.G, color.B);
    }

    private GUIElement Rect(float x, float y, float width, float height, (int R, int G, int B) color, float opacity = 1)
    {
        var element = GlobalProperties.Graphics.CreateRect(Player, x, y, width, height);
        _elements.Add(element);
        element.SetColor(color.R, color.G, color.B);
        if (opacity < 1) element.SetOpacity(opacity, 0);
        return element;
    }

    private GUIElement Text(string text, float x, float y, (int R, int G, int B)? color = null)
    {
        var element = GlobalProperties.Graphics.CreateText(Player, 0, text, x, y);
        _elements.Add(element);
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
        _yesButton = _noButton = _nextButton = GUIElement.Null;
    }
}
