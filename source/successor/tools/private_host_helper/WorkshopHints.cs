using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace EHR.PrivateHost;

// The unmodded guest sees stock rows and one selected game recipe in its
// own suffix. Never enumerate the host's factories, stock or affected players.
internal sealed class WorkshopHints
{
    private static readonly Regex StockLine = new(@"^\s*([BIF]):\s+(.+)$", RegexOptions.CultureInvariant);
    private static readonly Regex Quantity = new(@"^\s*(\d{1,5})\s+([A-Za-z0-9+]{1,24})\s*$",
                                                   RegexOptions.CultureInvariant);
    private static readonly Regex Highlight = new(
        @"#00ff00(?:ff)?>\d{1,5}</color>\s+([^,<>\n]+(?:<sub>\d+</sub>[^,<>\n]*)*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Subscript = new(@"</?sub>", RegexOptions.IgnoreCase);
    private Dictionary<string, int> lastStock = new(), lastCost = new(), lastYield = new();
    private string selection = "";
    private int changes, completed;

    private static bool Parse(string row, Dictionary<string, int> into)
    {
        foreach (string piece in row.Split(','))
        {
            var m = Quantity.Match(piece);
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out int n) || n <= 0 ||
                !into.TryAdd(m.Groups[2].Value, n) || into.Count > 40) return false;
        }
        return true;
    }

    internal void Observe(string shown, string coloured, ISet<string> cues)
    {
        var stock = new Dictionary<string, int>();
        var cost = new Dictionary<string, int>();
        var yield = new Dictionary<string, int>();
        string selected = "";
        bool basic = false, valid = true;
        foreach (var line in shown.Split('\n'))
        {
            var group = StockLine.Match(line);
            if (group.Success)
            {
                if (group.Groups[1].Value == "B") basic = true;
                valid &= Parse(group.Groups[2].Value, stock);
            }
            else if (line.Contains(" → ", StringComparison.Ordinal))
            {
                var sides = line.Split(" → ");
                if (sides.Length != 2 || selected.Length != 0 || !Parse(sides[0], cost) || !Parse(sides[1], yield))
                    valid = false;
                selected = line.Trim();
            }
        }
        if (!valid || !basic)
        {
            lastStock.Clear();
            lastCost.Clear();
            lastYield.Clear();
            return;
        }
        if (stock.ContainsKey("Coal") && stock.ContainsKey("IO")) cues.Add("vent-stock");
        foreach (Match highlighted in Highlight.Matches(coloured))
        {
            string symbol = Subscript.Replace(highlighted.Groups[1].Value, "").Trim();
            if (!stock.ContainsKey(symbol)) continue;
            // Only the guest's green availability indicator authorizes a special use.
            if (symbol is "Grenade" or "H2SO4") cues.Add("workshop-attack");
            if (symbol == "CH3NH2") cues.Add("workshop-vent");
        }
        if (selected.Length > 0)
        {
            if (selection != selected) ++changes;
            cues.Add("workshop-menu");
            cues.Add("process-" + changes);
            if (cost.All(e => stock.GetValueOrDefault(e.Key) >= e.Value))
                cues.Add("workshop-ready");
        }
        // Decreasing inputs and increasing outputs must both be visible. A
        // changing timer or replenishing stock on its own is insufficient.
        if (lastCost.Count > 0 && lastYield.Count > 0 &&
            lastCost.All(e => lastStock.GetValueOrDefault(e.Key) - stock.GetValueOrDefault(e.Key) >= e.Value) &&
            lastYield.All(e => stock.GetValueOrDefault(e.Key) - lastStock.GetValueOrDefault(e.Key) >= e.Value))
            ++completed;
        if (completed > 0) cues.Add("produced-" + completed);
        lastStock = stock;
        lastCost = cost;
        lastYield = yield;
        selection = selected;
    }
}
