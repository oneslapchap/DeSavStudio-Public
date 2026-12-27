using GameFactory.Core;

namespace GameFactory.Web;

// Build around a traversable route. Godot still has to solve and replay the result under the actual rules.
internal static class PuzzleLayouts
{
    // Find a simple path that visits every objective, opening as few blocked squares as
    // possible. This also handles old walking mazes whose dead ends strand a trail hero.
    // Only the tiles on the route may change. The normal Godot solver must accept it.
    internal static GameDesign? OpenRoute(GameDesign design, CancellationToken ct)
    {
        int width = design.Board[0].Length;
        var tiles = string.Concat(design.Board).ToCharArray();
        int start = Array.IndexOf(tiles, '@');
        int goals = tiles.Count(tile => tile is '*' or 'E');
        var neighbors = new List<int>[tiles.Length];
        for (int i = 0; i < tiles.Length; i++)
        {
            var adjacent = new List<int>();
            if (i % width > 0) adjacent.Add(i - 1);
            if (i % width < width - 1) adjacent.Add(i + 1);
            if (i >= width) adjacent.Add(i - width);
            if (i + width < tiles.Length) adjacent.Add(i + width);
            neighbors[i] = adjacent.OrderBy(cell => tiles[cell] switch
            {
                '*' or 'E' => 0, '.' => 1, '#' => 2, _ => 3
            }).ToList();
        }
        var visited = new bool[tiles.Length];
        int remaining = 0, length = 0;
        bool Search(int cell, int needed, int allowed, int steps)
        {
            if (--remaining < 0) return false;
            if (remaining % 512 == 0) ct.ThrowIfCancellationRequested();
            if (tiles[cell] is '#' or 'X' && --allowed < 0) return false;
            if (tiles[cell] is '*' or 'E' && --needed == 0)
            {
                length = steps;
                return steps >= 3;
            }
            visited[cell] = true;
            foreach (var next in neighbors[cell])
            {
                if (!visited[next] && Search(next, needed, allowed, steps + 1))
                {
                    if (tiles[cell] is '#' or 'X') tiles[cell] = '.';
                    return true;
                }
            }
            visited[cell] = false;
            return false;
        }
        for (int openings = 1; openings <= 6; openings++)
        {
            remaining = 40_000;
            if (!Search(start, goals, openings, 0)) continue;
            var board = Enumerable.Range(0, design.Board.Length).Select(y => new string(tiles, y * width, width)).ToArray();
            return design with { Board = board, Moves = Math.Max(design.Moves, length + 2) };
        }
        return null;
    }

    internal static GameDesign Build(GameDesign design, int number)
    {
        int chapter = Math.Clamp((number - 1) / 4, 0, 3);
        string[] themes = ["reef", "ember", "orchid", "grove"];
        design = design with { Theme = themes[(Array.IndexOf(themes, design.Theme) + 1) % themes.Length] };
        return design.Goal switch
        {
            "deliver" => Cargo(design, chapter),
            "paint" => Terraces(design, chapter),
            _ when design.Movement == "slide" => Terraces(design, chapter),
            _ => Maze(design, chapter)
        };
    }

    // Originally all collect boards silently changed to 'walk'. Place the pickups on one
    // continuous path when tiles disappear, so a player never has to backtrack through a wall.
    private static GameDesign Maze(GameDesign design, int chapter)
    {
        int width = chapter == 0 ? 7 : 9, height = chapter <= 1 ? 5 : 7;
        var rows = Grid(width, height, '#');
        var cells = new List<(int X, int Y, int Depth)>();
        var deepest = new List<(int X, int Y)>();
        var path = new List<(int X, int Y)>();
        void Carve(int x, int y)
        {
            rows[y][x] = '.';
            cells.Add((x, y, path.Count * 2));
            path.Add((x, y));
            if (path.Count > deepest.Count) deepest = [.. path];
            (int X, int Y)[] directions = [(0, 1), (0, -1), (1, 0), (-1, 0)];
            Random.Shared.Shuffle(directions);
            foreach (var (dx, dy) in directions)
            {
                int nx = x + 2 * dx, ny = y + 2 * dy;
                if (nx < 0 || nx >= width || ny < 0 || ny >= height || rows[ny][nx] != '#') continue;
                rows[y + dy][x + dx] = '.';
                Carve(nx, ny);
            }
            path.RemoveAt(path.Count - 1);
        }
        int startX = Random.Shared.Next((width + 1) / 2) * 2, startY = Random.Shared.Next((height + 1) / 2) * 2;
        Carve(startX, startY);
        rows[startY][startX] = '@';
        var exit = deepest[^1];
        bool collect = design.Goal == "collect";
        rows[exit.Y][exit.X] = collect ? '*' : 'E';
        int steps = 2 * (deepest.Count - 1);
        if (collect)
        {
            if (design.Movement == "trail")
            {
                for (int i = 1; i < chapter + 3; i++)
                {
                    var point = deepest[Math.Clamp(i * deepest.Count / (chapter + 3), 1, deepest.Count - 2)];
                    rows[point.Y][point.X] = '*';
                }
            }
            else
            {
                foreach (var cell in cells.Where(cell => cell.Depth > 0 && (cell.X, cell.Y) != exit)
                    .OrderBy(_ => Random.Shared.Next()).Take(1 + chapter))
                    rows[cell.Y][cell.X] = '*';
                steps = 4 * (cells.Count - 1) - steps;
            }
        }
        for (int y = 1; y < height; y += 2)
            rows[y][1 + 2 * Random.Shared.Next(width / 2)] = 'X';
        return Finish(design, rows, steps + 3 - chapter);
    }

    // Zig-zag corridors have solid brakes at every turn for sliding heroes.
    private static GameDesign Terraces(GameDesign design, int chapter)
    {
        int width = Random.Shared.Next(6, 11), height = chapter < 2 ? 5 : 7;
        var rows = Grid(width, height, '#');
        var x = 0;
        for (int y = 0; y < height; y += 2)
        {
            var end = y % 4 == 0 ? Random.Shared.Next(width - 3, width) : Random.Shared.Next(0, 2);
            for (int i = Math.Min(x, end); i <= Math.Max(x, end); i++) rows[y][i] = '.';
            if (design.Goal == "collect" && (y == height - 1 || y > 0 || chapter >= 1))
                rows[y][end] = '*';
            if (y + 1 < height)
            {
                rows[y + 1][end] = '.';
                // Spikes off the route, never a substitute for a slide brake.
                var hazards = Enumerable.Range(0, width).Where(i => i != x && Math.Abs(i - end) >= 2).ToArray();
                rows[y + 1][hazards[Random.Shared.Next(hazards.Length)]] = 'X';
            }
            x = end;
        }
        rows[0][0] = '@';
        if (design.Goal == "escape") rows[^1][x] = 'E';
        int steps = design.Movement == "slide" ? height : rows.Sum(row => row.Count(tile => tile == '.'));
        return Finish(design, rows, steps + Math.Max(0, 2 - chapter));
    }

    private static GameDesign Cargo(GameDesign design, int chapter)
    {
        int width = Random.Shared.Next(6, 10), height = chapter < 2 ? 5 : 6;
        var rows = Grid(width, height, '.');
        if (design.Movement == "walk")
        {
            int wall = Random.Shared.Next(2, width - 2);
            for (int y = 1; y < height - 1; y++) rows[y][wall] = '#';
            rows[1][wall - 1] = rows[1][wall + 1] = 'B';
            rows[^1][wall - 1] = rows[^1][wall + 1] = 'o';
            rows[height / 2][0] = 'X';
        }
        else
        {
            // Navigate down the first column and push horizontally from the corner.
            int box = Random.Shared.Next(1, width - 3);
            rows[^1][box] = 'B';
            rows[^1][width - 1] = 'o';
            for (int y = 1; y < height - 1; y++)
            {
                rows[y][Random.Shared.Next(1, width)] = '#';
                rows[y][Random.Shared.Next(1, width)] = 'X';
            }
        }
        rows[0][0] = '@';
        return Finish(design, rows, width + 4 * height - chapter * 2);
    }

    internal static GameDesign Arena(GameDesign design, int edition)
    {
        int width = Random.Shared.Next(7, 11), height = Random.Shared.Next(5, 9);
        var rows = Grid(width, height, '.');
        rows[0][0] = '@';
        rows[^1][^1] = rows[0][^1] = rows[^1][0] = '*';
        for (int y = 1; y < height - 1; y += 2)
            for (int x = 1; x < width - 1; x += 2)
                rows[y][x] = Random.Shared.Next(4) <= Math.Min(edition, 2) ? 'X' : '#';
        return Finish(design with { Goal = "collect", Movement = "walk" }, rows, 50);
    }

    private static char[][] Grid(int width, int height, char initial) =>
        Enumerable.Range(0, height).Select(_ => new string(initial, width).ToCharArray()).ToArray();

    private static GameDesign Finish(GameDesign design, char[][] rows, int moves)
    {
        if (Random.Shared.Next(2) == 1) Array.Reverse(rows);
        if (Random.Shared.Next(2) == 1) foreach (var row in rows) Array.Reverse(row);
        return design with { Board = rows.Select(row => new string(row)).ToArray(), Moves = Math.Clamp(moves, 4, 100) };
    }
}
