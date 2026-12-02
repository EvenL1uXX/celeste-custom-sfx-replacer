using System;
using System.Linq;
using System.Reflection;

class P {
    static void Main() {
        var asm = Assembly.LoadFrom(System.IO.Path.Combine(AppContext.BaseDirectory, "CustomSfxReplacer.dll"));
        var t = asm.GetType("CustomSfxReplacer.SfxSlots", true);
        var all = ((Array)t.GetField("All", BindingFlags.Public | BindingFlags.Static).GetValue(null)).Cast<object>().ToArray();
        Console.WriteLine("SLOTS=" + all.Length);
        int kevin = 0, loops = 0;
        foreach (var s in all) {
            var id = (string)s.GetType().GetProperty("Id").GetValue(s);
            var evs = (string[])s.GetType().GetProperty("Events").GetValue(s);
            if (id.StartsWith("kevin")) { kevin++; Console.WriteLine("KEVIN " + id + " -> " + string.Join(" | ", evs)); }
            if (evs != null && evs.Any(e => e.IndexOf("_loop", StringComparison.OrdinalIgnoreCase) >= 0)) loops++;
        }
        Console.WriteLine("KEVIN_COUNT=" + kevin);
        Console.WriteLine("SLOTS_WITH_LOOP_EVENT=" + loops);
        foreach (var g in all.GroupBy(s => s.GetType().GetProperty("Category").GetValue(s)))
            Console.WriteLine("CAT " + g.Key + "=" + g.Count());
        var find = t.GetMethod("Find", BindingFlags.Public | BindingFlags.Static);
        var hit = find.Invoke(null, new object[] { "event:/game/06_reflection/crushblock_move_loop" });
        Console.WriteLine("FIND_MOVE_LOOP=" + (hit == null ? "null" : (string)hit.GetType().GetProperty("Id").GetValue(hit)));
    }
}
