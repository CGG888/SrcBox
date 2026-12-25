using System;
using System.Collections.Generic;
using System.Linq;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Shared selection and visibility rules for the reminder manager.
    /// </summary>
    public static class ReminderListPolicy
    {
        public static List<ScheduledReminder> FilterAndSort(IEnumerable<ScheduledReminder> reminders, bool onlyFuture, DateTime nowUtc)
        {
            var query = reminders ?? Enumerable.Empty<ScheduledReminder>();
            if (onlyFuture)
            {
                // Overdue reminders stay visible until they are completed; completed history stays in the full view.
                query = query.Where(x => x.StartAtUtc >= nowUtc || !x.Completed);
            }
            return query.OrderBy(x => x.StartAtUtc).ToList();
        }

        public static List<ScheduledReminder> ResolveDeletionTargets(
            IEnumerable<ScheduledReminder> visibleItems,
            IEnumerable<ScheduledReminder>? selectedRows)
        {
            var visible = (visibleItems ?? Enumerable.Empty<ScheduledReminder>()).ToList();
            var checkedItems = visible.Where(x => x.Selected).ToList();
            if (checkedItems.Count > 0) return checkedItems;

            // The table can retain a selected row that is no longer in the filtered collection.
            var visibleIds = new HashSet<string>(visible.Select(x => x.Id), StringComparer.Ordinal);
            return (selectedRows ?? Enumerable.Empty<ScheduledReminder>())
                .Where(x => visibleIds.Contains(x.Id))
                .GroupBy(x => x.Id)
                .Select(group => group.First())
                .ToList();
        }
    }
}
