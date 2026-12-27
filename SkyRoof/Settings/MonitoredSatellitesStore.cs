using Newtonsoft.Json;
using VE3NEA;

namespace SkyRoof
{
  public class MonitoredSatelliteEntry
  {
    public string SatelliteId = "";
    public string? TransmitterId;
    public AutoRecordMode AutoRecordMode = AutoRecordMode.Off;
    public bool AutoRotator;
  }

  public class MonitoredSatelliteList
  {
    public string Id = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public List<MonitoredSatelliteEntry> Entries = new();

    public override string ToString() => Name;
  }

  public class MonitoredSatellitesStore
  {
    public string SelectedListId = "";
    public List<MonitoredSatelliteList> Lists = new();
    public string? UninterruptedSatelliteId;
    public DateTime UninterruptedPassStartUtc;
    public DateTime UninterruptedPassEndUtc;
    public int UninterruptedOrbit;
    public string? PassOnlyRecordSatelliteId;
    public DateTime PassOnlyRecordPassStartUtc;
    public DateTime PassOnlyRecordPassEndUtc;
    public int PassOnlyRecordOrbit;
    public AutoRecordMode PassOnlyRecordMode = AutoRecordMode.Off;

    public MonitoredSatelliteList? CurrentList =>
      Lists.FirstOrDefault(l => l.Id == SelectedListId) ?? Lists.FirstOrDefault();

    public List<MonitoredSatelliteEntry> CurrentEntries => CurrentList?.Entries ?? new List<MonitoredSatelliteEntry>();

    public IReadOnlyList<string> GetSatelliteIds() =>
      CurrentEntries.Select(e => e.SatelliteId).Where(id => !string.IsNullOrWhiteSpace(id)).ToList();

    public bool Contains(string satId) =>
      CurrentEntries.Any(e => e.SatelliteId == satId);

    public MonitoredSatelliteEntry? FindEntry(string satId) =>
      CurrentEntries.FirstOrDefault(e => e.SatelliteId == satId);

    public void AddEntry(SatnogsDbSatellite sat, string? transmitterId = null)
    {
      if (Contains(sat.sat_id)) return;

      transmitterId ??= sat.Transmitters.FirstOrDefault()?.uuid;

      CurrentEntries.Add(new MonitoredSatelliteEntry
      {
        SatelliteId = sat.sat_id,
        TransmitterId = transmitterId,
      });
      SaveToFile();
    }

    public void RemoveEntry(string satId)
    {
      CurrentEntries.RemoveAll(e => e.SatelliteId == satId);
      if (UninterruptedSatelliteId == satId) ClearUninterruptedPass(save: false);
      if (PassOnlyRecordSatelliteId == satId) ClearPassOnlyRecord(save: false);
      SaveToFile();
    }

    public void ToggleEntry(SatnogsDbSatellite sat, string? transmitterId = null)
    {
      if (Contains(sat.sat_id))
        RemoveEntry(sat.sat_id);
      else
        AddEntry(sat, transmitterId);
    }

    public void MoveEntry(int fromIndex, int toIndex)
    {
      var entries = CurrentEntries;
      if (fromIndex < 0 || fromIndex >= entries.Count) return;
      toIndex = Math.Max(0, Math.Min(toIndex, entries.Count - 1));
      if (fromIndex == toIndex) return;

      var entry = entries[fromIndex];
      entries.RemoveAt(fromIndex);
      entries.Insert(toIndex, entry);
      SaveToFile();
    }

    public MonitoredSatelliteList CreateList(string name)
    {
      var list = new MonitoredSatelliteList { Name = name.Trim() };
      Lists.Add(list);
      SelectedListId = list.Id;
      SaveToFile();
      return list;
    }

    public MonitoredSatelliteList CloneList(MonitoredSatelliteList source, string name)
    {
      var clone = new MonitoredSatelliteList
      {
        Name = name.Trim(),
        Entries = source.Entries.Select(e => new MonitoredSatelliteEntry
        {
          SatelliteId = e.SatelliteId,
          TransmitterId = e.TransmitterId,
          AutoRecordMode = e.AutoRecordMode,
          AutoRotator = e.AutoRotator,
        }).ToList(),
      };
      Lists.Add(clone);
      SelectedListId = clone.Id;
      SaveToFile();
      return clone;
    }

    public void RenameList(MonitoredSatelliteList list, string name)
    {
      string trimmed = name.Trim();
      if (string.IsNullOrWhiteSpace(trimmed) || trimmed == list.Name) return;
      list.Name = trimmed;
      SaveToFile();
    }

    public void SelectList(string listId)
    {
      if (!Lists.Any(l => l.Id == listId)) return;
      SelectedListId = listId;
      SaveToFile();
    }

    public void ApplyEntryToSelector(Context ctx, MonitoredSatelliteEntry entry)
    {
      var sat = ctx.SatnogsDb?.GetSatellite(entry.SatelliteId);
      if (sat == null) return;

      ctx.SatelliteSelector.SetSelectedSatellite(sat);

      var tx = sat.Transmitters.FirstOrDefault(t => t.uuid == entry.TransmitterId)
        ?? sat.Transmitters.FirstOrDefault();
      if (tx != null)
        ctx.SatelliteSelector.SetSelectedTransmitter(tx);
    }

    public void ApplyMonitoredTransmitterForSelectedSat(Context ctx)
    {
      var sat = ctx.SatelliteSelector.SelectedSatellite;
      if (sat == null) return;

      var entry = FindEntry(sat.sat_id);
      if (entry == null) return;

      var tx = sat.Transmitters.FirstOrDefault(t => t.uuid == entry.TransmitterId)
        ?? sat.Transmitters.FirstOrDefault();
      if (tx == null) return;
      if (ctx.SatelliteSelector.SelectedTransmitter?.uuid == tx.uuid) return;

      ctx.SatelliteSelector.SetSelectedTransmitter(tx);
    }

    public void SyncTransmitterFromSelector(Context ctx, string satId)
    {
      var entry = FindEntry(satId);
      if (entry == null) return;

      string? txId = ctx.SatelliteSelector.SelectedTransmitter?.uuid;
      if (txId == entry.TransmitterId) return;

      entry.TransmitterId = txId;
      SaveToFile();
    }

    private static string GetFileName() =>
      Path.Combine(Utils.GetUserDataFolder(), "MonitoredSatellites.json");

    public void LoadFromFile(Settings settings)
    {
      string path = GetFileName();
      if (File.Exists(path))
      {
        JsonConvert.PopulateObject(File.ReadAllText(path), this);
        Sanitize(null);
        return;
      }

      MigrateFromSettings(settings);
      SaveToFile();
    }

    private void MigrateFromSettings(Settings settings)
    {
      Lists.Clear();
      var list = new MonitoredSatelliteList { Name = "Default" };
      var satSettings = settings.Satellites;

      foreach (var satId in satSettings.MonitoredSatelliteIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct())
      {
        satSettings.SatelliteCustomizations.TryGetValue(satId, out var cust);
        list.Entries.Add(new MonitoredSatelliteEntry
        {
          SatelliteId = satId,
          TransmitterId = cust?.SelectedTransmitterId,
          AutoRecordMode = cust?.AutoRecordMode ?? AutoRecordMode.Off,
        });
      }

      Lists.Add(list);
      SelectedListId = list.Id;

      // stop re-writing migrated data into Settings.json
      satSettings.MonitoredSatelliteIds.Clear();
    }

    public void SaveToFile()
    {
      File.WriteAllText(GetFileName(), JsonConvert.SerializeObject(this, Formatting.Indented));
    }

    public void Sanitize(SatnogsDb? db)
    {
      Lists.RemoveAll(l => string.IsNullOrWhiteSpace(l.Name));

      if (Lists.Count == 0)
        Lists.Add(new MonitoredSatelliteList { Name = "Default" });

      foreach (var list in Lists)
      {
        list.Entries.RemoveAll(e => string.IsNullOrWhiteSpace(e.SatelliteId));

        if (db != null)
          list.Entries.RemoveAll(e => db.GetSatellite(e.SatelliteId) == null);

        foreach (var entry in list.Entries)
        {
          if (db == null) continue;
          var sat = db.GetSatellite(entry.SatelliteId);
          if (sat == null) continue;

          if (!string.IsNullOrEmpty(entry.TransmitterId) &&
              !sat.Transmitters.Any(t => t.uuid == entry.TransmitterId))
            entry.TransmitterId = sat.Transmitters.FirstOrDefault()?.uuid;
        }

        // dedupe while preserving order
        var seen = new HashSet<string>();
        list.Entries = list.Entries.Where(e => seen.Add(e.SatelliteId)).ToList();
      }

      if (string.IsNullOrEmpty(SelectedListId) || !Lists.Any(l => l.Id == SelectedListId))
        SelectedListId = Lists[0].Id;

      ExpireUninterruptedPass(DateTime.UtcNow);
      ExpirePassOnlyRecord(DateTime.UtcNow);
      if (!string.IsNullOrEmpty(UninterruptedSatelliteId) &&
          db != null && db.GetSatellite(UninterruptedSatelliteId) == null)
        ClearUninterruptedPass(save: false);
      if (!string.IsNullOrEmpty(PassOnlyRecordSatelliteId) &&
          db != null && db.GetSatellite(PassOnlyRecordSatelliteId) == null)
        ClearPassOnlyRecord(save: false);
    }

    public void SetUninterruptedPass(SatellitePass pass)
    {
      UninterruptedSatelliteId = pass.Satellite.sat_id;
      UninterruptedPassStartUtc = pass.StartTime;
      UninterruptedPassEndUtc = pass.EndTime;
      UninterruptedOrbit = pass.OrbitNumber;
      SaveToFile();
    }

    public void ClearUninterruptedPass(bool save = true)
    {
      UninterruptedSatelliteId = null;
      UninterruptedPassStartUtc = default;
      UninterruptedPassEndUtc = default;
      UninterruptedOrbit = 0;
      if (save) SaveToFile();
    }

    public bool IsUninterruptedPass(SatellitePass pass)
    {
      ExpireUninterruptedPass(DateTime.UtcNow);
      return PassMatchesUninterrupted(pass);
    }

    public SatellitePass? FindUninterruptedPass(IReadOnlyList<SatellitePass> passes, DateTime atTime)
    {
      ExpireUninterruptedPass(atTime);
      if (string.IsNullOrEmpty(UninterruptedSatelliteId)) return null;

      return passes.FirstOrDefault(p =>
        p.Satellite.sat_id == UninterruptedSatelliteId &&
        p.StartTime <= atTime && p.EndTime > atTime &&
        PassMatchesUninterrupted(p));
    }

    public SatellitePass? FindUninterruptedPassOrUpcoming(IReadOnlyList<SatellitePass> passes, DateTime atTime)
    {
      ExpireUninterruptedPass(atTime);
      if (string.IsNullOrEmpty(UninterruptedSatelliteId)) return null;

      return passes
        .Where(p => p.Satellite.sat_id == UninterruptedSatelliteId && p.EndTime > atTime && PassMatchesUninterrupted(p))
        .OrderBy(p => p.StartTime)
        .FirstOrDefault();
    }

    void ExpireUninterruptedPass(DateTime atTime)
    {
      if (string.IsNullOrEmpty(UninterruptedSatelliteId)) return;
      if (UninterruptedPassEndUtc > atTime) return;
      ClearUninterruptedPass();
    }

    bool PassMatchesUninterrupted(SatellitePass pass) =>
      PassMatches(pass, UninterruptedSatelliteId, UninterruptedOrbit, UninterruptedPassStartUtc, UninterruptedPassEndUtc);

    public void SetPassOnlyRecord(SatellitePass pass, AutoRecordMode mode)
    {
      PassOnlyRecordSatelliteId = pass.Satellite.sat_id;
      PassOnlyRecordPassStartUtc = pass.StartTime;
      PassOnlyRecordPassEndUtc = pass.EndTime;
      PassOnlyRecordOrbit = pass.OrbitNumber;
      PassOnlyRecordMode = mode;
      SaveToFile();
    }

    public void ClearPassOnlyRecord(bool save = true)
    {
      PassOnlyRecordSatelliteId = null;
      PassOnlyRecordPassStartUtc = default;
      PassOnlyRecordPassEndUtc = default;
      PassOnlyRecordOrbit = 0;
      PassOnlyRecordMode = AutoRecordMode.Off;
      if (save) SaveToFile();
    }

    public bool IsPassOnlyRecord(SatellitePass pass, AutoRecordMode mode)
    {
      ExpirePassOnlyRecord(DateTime.UtcNow);
      return PassOnlyRecordMode == mode && PassMatchesPassOnlyRecord(pass);
    }

    public SatellitePass? FindPassOnlyRecordPass(IReadOnlyList<SatellitePass> passes, DateTime atTime)
    {
      ExpirePassOnlyRecord(atTime);
      if (string.IsNullOrEmpty(PassOnlyRecordSatelliteId) || PassOnlyRecordMode == AutoRecordMode.Off)
        return null;

      return passes.FirstOrDefault(p =>
        p.Satellite.sat_id == PassOnlyRecordSatelliteId &&
        p.StartTime <= atTime && p.EndTime > atTime &&
        PassMatchesPassOnlyRecord(p));
    }

    void ExpirePassOnlyRecord(DateTime atTime)
    {
      if (string.IsNullOrEmpty(PassOnlyRecordSatelliteId)) return;
      if (PassOnlyRecordPassEndUtc > atTime) return;
      ClearPassOnlyRecord();
    }

    bool PassMatchesPassOnlyRecord(SatellitePass pass) =>
      PassMatches(pass, PassOnlyRecordSatelliteId, PassOnlyRecordOrbit, PassOnlyRecordPassStartUtc, PassOnlyRecordPassEndUtc);

    static bool PassMatches(SatellitePass pass, string? satId, int orbit, DateTime startUtc, DateTime endUtc)
    {
      if (pass.Satellite.sat_id != satId) return false;
      if (orbit != 0) return pass.OrbitNumber == orbit;
      return pass.StartTime < endUtc && pass.EndTime > startUtc;
    }

    /// <summary>Who auto-tuning would select among active passes at the given time.</summary>
    public string? GetAutoMonitoredSatelliteId(
      IReadOnlyList<SatellitePass> passes,
      DateTime atTime,
      int minElDeg)
    {
      var held = FindUninterruptedPass(passes, atTime);
      if (held != null) return held.Satellite.sat_id;
      return GetAutoMonitoredSatelliteId(CurrentEntries, passes, atTime, minElDeg);
    }

    /// <summary>Who auto-tuning would select among active passes at the given time.</summary>
    public static string? GetAutoMonitoredSatelliteId(
      IReadOnlyList<MonitoredSatelliteEntry> entries,
      IReadOnlyList<SatellitePass> passes,
      DateTime atTime,
      int minElDeg)
    {
      var activeById = passes
        .Where(p => p.StartTime <= atTime && p.EndTime > atTime)
        .GroupBy(p => p.Satellite.sat_id)
        .ToDictionary(g => g.Key, g => g.First());

      if (activeById.Count == 0) return null;

      bool anyMeets = activeById.Values.Any(p => p.MaxElevation >= minElDeg);

      foreach (var entry in entries)
      {
        if (!activeById.TryGetValue(entry.SatelliteId, out var pass)) continue;
        if (!anyMeets || pass.MaxElevation >= minElDeg)
          return entry.SatelliteId;
      }

      return null;
    }

    /// <summary>Satellite auto-tuning will switch to next (null when none or auto tuning off).</summary>
    public string? PredictNextAutoMonitoredSatelliteId(
      IReadOnlyList<SatellitePass> passes,
      DateTime now,
      int minElDeg,
      bool autoMonitorEnabled)
    {
      if (!autoMonitorEnabled) return null;

      var entries = CurrentEntries;
      if (entries.Count == 0) return null;

      string? current = GetAutoMonitoredSatelliteId(passes, now, minElDeg);
      if (current == null)
        return GetNextUpcomingAutoMonitoredSatelliteId(passes, now, minElDeg);

      var currentPass = passes.FirstOrDefault(p =>
        p.Satellite.sat_id == current && p.StartTime <= now && p.EndTime > now);
      if (currentPass == null)
        return GetNextUpcomingAutoMonitoredSatelliteId(passes, now, minElDeg);

      var heldUpcoming = FindUninterruptedPassOrUpcoming(passes, now);
      if (heldUpcoming != null && heldUpcoming.StartTime > now && heldUpcoming.StartTime < currentPass.EndTime)
        return heldUpcoming.Satellite.sat_id;

      // a held pass cannot be interrupted by a higher-priority satellite
      if (FindUninterruptedPass(passes, now) == null)
      {
        int curIdx = entries.FindIndex(e => e.SatelliteId == current);

        for (int i = 0; i < curIdx; i++)
        {
          var entry = entries[i];
          var preempt = passes
            .Where(p => p.Satellite.sat_id == entry.SatelliteId
              && p.StartTime > now && p.StartTime < currentPass.EndTime)
            .OrderBy(p => p.StartTime)
            .FirstOrDefault();
          if (preempt != null && WouldBeAutoMonitoredAtPassStart(passes, preempt, minElDeg))
            return entry.SatelliteId;
        }
      }

      var atEnd = GetAutoMonitoredSatelliteId(passes, currentPass.EndTime, minElDeg);
      if (atEnd != null)
        return atEnd;

      return GetNextUpcomingAutoMonitoredSatelliteId(passes, currentPass.EndTime, minElDeg);
    }

    private bool WouldBeAutoMonitoredAtPassStart(
      IReadOnlyList<SatellitePass> passes,
      SatellitePass pass,
      int minElDeg) =>
      GetAutoMonitoredSatelliteId(passes, pass.StartTime, minElDeg) == pass.Satellite.sat_id;

    private string? GetNextUpcomingAutoMonitoredSatelliteId(
      IReadOnlyList<SatellitePass> passes,
      DateTime afterTime,
      int minElDeg)
    {
      SatellitePass? soonest = null;
      string? soonestId = null;

      var held = FindUninterruptedPassOrUpcoming(passes, afterTime);
      if (held != null && held.StartTime > afterTime)
        return held.Satellite.sat_id;

      foreach (var entry in CurrentEntries)
      {
        var next = passes
          .Where(p => p.Satellite.sat_id == entry.SatelliteId && p.StartTime > afterTime)
          .OrderBy(p => p.StartTime)
          .FirstOrDefault();
        if (next == null) continue;
        if (!WouldBeAutoMonitoredAtPassStart(passes, next, minElDeg)) continue;

        if (soonest == null || next.StartTime < soonest.StartTime)
        {
          soonest = next;
          soonestId = entry.SatelliteId;
        }
      }

      return soonestId;
    }
  }
}
