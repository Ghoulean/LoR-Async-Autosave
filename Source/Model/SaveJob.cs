using System;
using System.Collections.Generic;
using System.Linq;

namespace AsyncAutosave.Model
{
    internal sealed record SaveJob(
        int Slot,
        string FinalPath,
        string TempPath,
        object Snapshot,
        double SnapshotMs,
        IReadOnlyList<Action<bool>> Callbacks)
    {
        public static SaveJob Create(int slot, string finalPath, string tempPath, object snapshot,
            double snapshotMs, Action<bool> callback)
        {
            IReadOnlyList<Action<bool>> callbacks = callback == null
                ? Array.Empty<Action<bool>>()
                : new[] { callback };
            return new SaveJob(slot, finalPath, tempPath, snapshot, snapshotMs, callbacks);
        }

        public SaveJob SupersededBy(SaveJob newer)
        {
            return this with
            {
                Snapshot = newer.Snapshot,
                SnapshotMs = newer.SnapshotMs,
                Callbacks = Callbacks.Concat(newer.Callbacks).ToArray(),
            };
        }
    }
}
