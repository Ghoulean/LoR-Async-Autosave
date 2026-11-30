using System;
using System.Collections.Generic;
using System.Linq;

namespace AsyncAutosave.Model
{
    internal sealed record WriterJobTracker(IReadOnlyList<SaveJob> PendingJobs, int Writing)
    {
        public static readonly WriterJobTracker Empty = new WriterJobTracker(Array.Empty<SaveJob>(), 0);

        public bool IsBusy => PendingJobs.Count > 0 || Writing > 0;

        public bool HasPendingJobs => PendingJobs.Count > 0;

        public static WriterJobTracker Enqueue(WriterJobTracker state, SaveJob job)
        {
            bool isSaveSlotQueued = state.PendingJobs.Any(p => p.Slot == job.Slot);
            IReadOnlyList<SaveJob> pendingJobs = isSaveSlotQueued
                ? state.PendingJobs.Select(p => p.Slot == job.Slot ? p.SupersededBy(job) : p).ToArray()
                : state.PendingJobs.Concat(new[] { job }).ToArray();
            return state with { PendingJobs = pendingJobs };
        }

        public static (WriterJobTracker Next, SaveJob Job) TakeNext(WriterJobTracker state)
        {
            WriterJobTracker next = state with
            {
                PendingJobs = state.PendingJobs.Skip(1).ToArray(),
                Writing = state.Writing + 1,
            };
            return (next, state.PendingJobs[0]);
        }

        public static WriterJobTracker Finish(WriterJobTracker state)
        {
            return state with { Writing = state.Writing - 1 };
        }
    }
}
