using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using GilDelta.Characters;
using GilDelta.Events;
using GilDelta.Events.Rules;
using GilDelta.Ipc;
using GilDelta.Localization;
using GilDelta.Storage;
using GilDelta.Wallet;
using GilDelta.Windows;
using GilDelta.Windows.Dashboard;
using GilDelta.Windows.Widget;

namespace GilDelta;

public sealed partial class Plugin
{
    // --- Configuration ------------------------------------------------------

    /// <summary>
    /// Saves the configuration a few seconds after it last changed, so a crash no longer
    /// loses every setting changed this session. Framework thread only: every writer of
    /// <see cref="_config"/> runs on it too (draw and framework update share the thread).
    /// </summary>
    private void PersistConfigIfChanged(DateTimeOffset now)
    {
        if (now - _lastConfigCheck < ConfigCheckInterval) return;
        _lastConfigCheck = now;

        if (_configSave.ShouldSave(_configText.Write(_config)))
            Service.PluginInterface.SavePluginConfig(_config);
    }

    // --- Startup ------------------------------------------------------------

    private void LoadPersistedState(string configDir)
    {
        TryLoadJson(Path.Combine(configDir, "characters.json"), _characters.LoadFrom, "characters.json");
        TryLoadJson(Path.Combine(configDir, "wallets.json"),    _snapshots.LoadFrom,  "wallets.json");

        foreach (var contentId in _stores.KnownContentIds())
        {
            try
            {
                LoadEventFile(contentId);
                _loadedCharacters.Add(contentId);
                _characters.EnsureKnown(contentId);
            }
            catch (Exception e)
            {
                Service.Log.Warning(e, $"GilDelta: loading the event log for content id {contentId} failed; existing rows are left as they are");
            }
        }

        InvalidateCharacterCache();

        // Information level on purpose: this is the line to ask a user for when
        // multi-character records look wrong.
        Service.Log.Information(
            "GilDelta: loaded {Events} gil records for {Characters} character(s) [{Ids}]",
            _log.All.Count, _loadedCharacters.Count, string.Join(",", _loadedCharacters));

        var now = DateTimeOffset.Now;
        _lastLocalDate = now.LocalDateTime.Date;

        // 🔴 Settlements are loaded and backfilled BEFORE retention runs. That ordering
        // is the whole point: a day whose events retention is about to delete still gets
        // its totals written down first, and on every later start the stored row is the
        // one that stands.
        LoadLedger(now);

        // Retention pass 1 of 2: at load, before the WalletWatcher exists, so nothing
        // can append while these files are being rewritten.
        ApplyRetention(now);
    }

    /// <summary>Loads one character's event file into the log; reports unreadable lines.</summary>
    private void LoadEventFile(ulong contentId)
    {
        var store = _stores.For(contentId);
        // The whole file or nothing: a read that breaks off half-way is tried again at the
        // character's login, and must not add its first half twice.
        var events = store.LoadAll().ToList();
        _log.AddRange(events);
        _loadedFiles.MarkLoaded(store.FilePath);
        if (store.LastLoadSkipped == 0) return;

        _eventBackupPending.Add(contentId);
        Service.Log.Warning(
            "GilDelta: 角色 {Character} 的事件檔有 {Skipped} 列讀不懂、已略過（第一個是第 {First} 列）；本次第一次整檔重寫前會先另存備份",
            contentId, store.LastLoadSkipped, store.LastLoadFirstSkipped);
    }

    private void LoadDailyFile(ulong contentId, string path)
    {
        var lossy = _ledger.LoadFrom(contentId, File.ReadAllText(path));
        _loadedFiles.MarkLoaded(path);
        _ledgerVersion++;
        if (lossy == 0) return;

        _dailyBackupPending.Add(contentId);
        Service.Log.Warning(
            "GilDelta: 角色 {Character} 的每日結算檔有 {Skipped} 列讀不懂或只讀懂一部分；本次第一次整檔重寫前會先另存備份",
            contentId, lossy);
    }

    /// <summary>
    /// Copies <paramref name="path"/> aside under a name that is not a bare content id, so
    /// no directory scan ever mistakes the copy for a character's file.
    /// </summary>
    /// <returns>false when the copy failed; the caller must not rewrite the file then.</returns>
    private static bool TryBackupBeforeRewrite(string path)
    {
        try
        {
            if (!File.Exists(path)) return true;

            var backup = $"{path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
            File.Copy(path, backup, overwrite: false);
            Service.Log.Warning("GilDelta: 整檔重寫前已另存備份 {Backup}", Path.GetFileName(backup));
            return true;
        }
        catch (Exception e)
        {
            Service.Log.Warning(e, $"GilDelta: backing up {Path.GetFileName(path)} failed");
            return false;
        }
    }

    // --- Daily settlements --------------------------------------------------

    private void LoadLedger(DateTimeOffset now)
    {
        try
        {
            Directory.CreateDirectory(_dailyRoot);
            foreach (var file in Directory.EnumerateFiles(_dailyRoot, "*.jsonl"))
            {
                // Same rule as EventStoreSet: a file whose name is not a bare content id
                // (backups, temp files, anything dropped in by hand) is skipped, never
                // guessed at.
                if (!ulong.TryParse(Path.GetFileNameWithoutExtension(file), out var cid)) continue;

                try
                {
                    LoadDailyFile(cid, file);
                }
                catch (Exception e)
                {
                    Service.Log.Warning(e, $"GilDelta: loading the daily settlements for content id {cid} failed; the file is left as it is this session");
                }
            }
        }
        catch (Exception e)
        {
            Service.Log.Warning(e, "GilDelta: reading the daily settlement folder failed");
        }

        try
        {
            foreach (var cid in _ledger.BackfillFromEvents(_log.All, DateOnly.FromDateTime(now.Date)))
                MarkLedgerDirty(cid);
        }
        catch (Exception e)
        {
            Service.Log.Warning(e, "GilDelta: rebuilding the daily settlements from the event log failed");
        }

        PersistLedger(now, force: true);

        // Information level on purpose: this is the line to ask a user for when the
        // daily settlement figures look wrong.
        Service.Log.Information(
            "GilDelta: 每日結算已載入 {Days} 天（{Characters} 個角色）",
            CountLedgerDays(), _ledger.ContentIds.Count);
    }

    /// <summary>
    /// One place that both queues the file rewrite and invalidates the dashboard's
    /// cached view. Splitting the two is how one of them ends up forgotten.
    /// </summary>
    private void MarkLedgerDirty(ulong contentId)
    {
        _ledgerDirty.Add(contentId);
        _ledgerVersion++;
    }

    private int CountLedgerDays()
    {
        var days = 0;
        foreach (var cid in _ledger.ContentIds) days += _ledger.For(cid).Count;
        return days;
    }

    private SerialJsonWriter DailyWriterFor(ulong contentId)
    {
        if (_dailyWriters.TryGetValue(contentId, out var writer)) return writer;

        writer = new SerialJsonWriter(
            Path.Combine(_dailyRoot, $"{contentId}.jsonl"),
            e => Service.Log.Warning(e, $"GilDelta: writing the daily settlements for content id {contentId} failed"));
        _dailyWriters[contentId] = writer;
        return writer;
    }

    /// <summary>
    /// Writes out every character whose settlements moved. Serialized here on the
    /// framework thread and handed to a background writer, so no dictionary is walked
    /// while a file is being written.
    /// </summary>
    private void PersistLedger(DateTimeOffset now, bool force)
    {
        if (_ledgerDirty.Count == 0) return;
        if (!force && now - _lastLedgerPersist < LedgerPersistInterval) return;

        _lastLedgerPersist = now;

        List<ulong>? retry = null;
        foreach (var contentId in _ledgerDirty)
        {
            try
            {
                var writer = DailyWriterFor(contentId);
                if (!_loadedFiles.MayReplace(writer.Path)) continue;

                if (_dailyBackupPending.Contains(contentId))
                {
                    if (!TryBackupBeforeRewrite(writer.Path))
                    {
                        (retry ??= new List<ulong>()).Add(contentId);
                        continue;
                    }
                    _dailyBackupPending.Remove(contentId);
                }

                writer.Queue(_ledger.Serialize(contentId));
            }
            catch (Exception e)
            {
                Service.Log.Warning(e, $"GilDelta: rendering the daily settlements for content id {contentId} failed");
            }
        }

        _ledgerDirty.Clear();
        if (retry is not null) _ledgerDirty.UnionWith(retry);
    }

    // --- Retention ----------------------------------------------------------

    /// <summary>
    /// Deletes records older than <see cref="Configuration.RetentionDays"/>, one
    /// character's file at a time - the unknown-owner bucket included.
    /// </summary>
    /// <remarks>
    /// 0 (the default, and therefore what every existing user has) means nothing is
    /// ever deleted; <see cref="Retention.CutoffFor"/> owns that rule.
    /// </remarks>
    private void ApplyRetention(DateTimeOffset now)
    {
        if (Retention.CutoffFor(_config.RetentionDays, now) is not { } cutoff) return;

        // Snapshot the ids: Prune mutates the buckets being walked.
        foreach (var contentId in new List<ulong>(_log.ContentIds))
        {
            int removed;
            try
            {
                removed = _log.Prune(contentId, cutoff);
            }
            catch (Exception e)
            {
                Service.Log.Warning(e, $"GilDelta: pruning content id {contentId} failed");
                continue;
            }

            if (removed == 0) continue;  // nothing deleted: no rewrite, no log line

            RewriteEventFile(contentId);

            Service.Log.Information(
                "保留 {Days} 天：已清除 {Removed} 筆早於 {Cutoff:yyyy-MM-dd HH:mm} 的紀錄（角色 {Character}）",
                _config.RetentionDays, removed, cutoff.LocalDateTime, LabelForLog(contentId));
        }
    }

    private string LabelForLog(ulong contentId) =>
        contentId == CharacterInfo.UnknownContentId
            ? $"{Strings.CharacterUnknown} ({contentId})"
            : $"{_characters.Get(contentId).Label} ({contentId})";

    /// <summary>
    /// Re-renders one character's whole file from the in-memory log. Only the list of
    /// references is copied here on the framework thread; serializing and writing go to
    /// the background through <see cref="SerialJsonWriter"/> (temp file + rename, last
    /// write wins). <see cref="GilEvent"/> is immutable, so the copy is safe to read there.
    /// </summary>
    private void RewriteEventFile(ulong contentId)
    {
        var store = _stores.For(contentId);
        if (!_loadedFiles.MayReplace(store.FilePath))
        {
            Service.Log.Warning("GilDelta: 角色 {Character} 的事件檔這次沒有讀成功，不整檔重寫；這次的修改不會存檔", contentId);
            return;
        }

        if (_eventBackupPending.Contains(contentId))
        {
            if (!TryBackupBeforeRewrite(store.FilePath)) return;
            _eventBackupPending.Remove(contentId);
        }

        var snapshot = _log.For(contentId).ToArray();
        var generation = _rewriteGeneration.GetValueOrDefault(contentId) + 1;
        _rewriteGeneration[contentId] = generation;

        _rewriteInFlight.Add(contentId);
        _appendSkippedDuringRewrite.Remove(contentId);
        EventWriterFor(contentId).Queue(() => store.SerializeAll(snapshot), generation);
    }

    private SerialJsonWriter EventWriterFor(ulong contentId)
    {
        if (_eventWriters.TryGetValue(contentId, out var writer)) return writer;

        writer = new SerialJsonWriter(
            _stores.PathFor(contentId),
            e => Service.Log.Warning(e, $"GilDelta: rewriting the event log for content id {contentId} failed"),
            generation => _rewriteCompleted.Enqueue((contentId, generation)));
        _eventWriters[contentId] = writer;
        return writer;
    }

    /// <summary>
    /// Closes the window between "copy for a rewrite" and "the rewrite lands": a gil
    /// event in that window skipped its append, so the file is re-rendered once the
    /// newest queued rewrite has landed. An older one landing changes nothing - the
    /// newer payload, rendered before that event, is still to be written over it.
    /// </summary>
    private void DrainCompletedRewrites()
    {
        while (_rewriteCompleted.TryDequeue(out var done))
        {
            if (_rewriteGeneration.GetValueOrDefault(done.ContentId) != done.Generation) continue;

            _rewriteInFlight.Remove(done.ContentId);
            if (_appendSkippedDuringRewrite.Remove(done.ContentId)) RewriteEventFile(done.ContentId);
        }
    }

    /// <remarks>
    /// Both files are caches that fill up again as characters log in, so an unreadable one
    /// is copied aside and then replaced rather than left alone.
    /// </remarks>
    private static void TryLoadJson(string path, Func<string, bool> load, string label)
    {
        try
        {
            if (!File.Exists(path) || load(File.ReadAllText(path))) return;
            Service.Log.Warning("GilDelta: {File} 有內容讀不懂，已略過", label);
        }
        catch (Exception e)
        {
            Service.Log.Warning(e, $"GilDelta: reading {label} failed");
        }
        TryBackupBeforeRewrite(path);
    }
}
