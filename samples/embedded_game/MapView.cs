using System.Text;
using Npc.Sdk;

namespace EmbeddedGame;

/// <summary>글자로 그린 지도. 숫자는 그 칸에 있는 사람 수다.</summary>
internal static class MapView
{
    public static string Draw(Village village, WorldCatalog catalog)
    {
        var people = new int[village.Width, village.Height];
        var marks = new Dictionary<Cell, char>();

        foreach (Character who in village.Characters.Values)
        {
            people[who.Cell.X, who.Cell.Y]++;
        }

        foreach (PlaceInfo place in catalog.Places)
        {
            marks[village.CellOf(place.Position)] = char.ToUpperInvariant(place.Kind[0]);
        }

        var text = new StringBuilder();

        for (int y = 0; y < village.Height; y++)
        {
            for (int x = 0; x < village.Width; x++)
            {
                var cell = new Cell(x, y);

                text.Append(people[x, y] switch
                {
                    > 9 => '*',
                    > 0 and int n => (char)('0' + n),
                    _ when village.IsRiver(cell) => village.IsBridge(cell) ? 'x' : '~',
                    _ when village.IsBridge(cell) => '=',
                    _ => marks.GetValueOrDefault(cell, '.'),
                });
            }

            text.AppendLine();
        }

        return text.ToString();
    }
}
