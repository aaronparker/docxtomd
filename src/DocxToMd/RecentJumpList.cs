using Windows.ApplicationModel;
using Windows.UI.StartScreen;

namespace DocxToMd;

internal static class RecentJumpList
{
    private const string Group = "Recent documents";

    internal static async Task UpdateAsync()
    {
        if (!AppSettings.HasPackageIdentity || !JumpList.IsSupported()) return;

        using var gate = new Semaphore(1, 1, @"Local\DocxToMd.JumpList." + Package.Current.Id.FamilyName);
        if (!await Task.Run(() => gate.WaitOne(TimeSpan.FromSeconds(15))))
            throw new TimeoutException("Timed out updating the Windows Jump List.");
        try
        {
            var list = await JumpList.LoadCurrentAsync();
            list.SystemGroupKind = JumpListSystemGroupKind.None;
            var previous = list.Items.Where(item => item.GroupName == Group)
                .GroupBy(item => item.Arguments, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            for (var i = list.Items.Count - 1; i >= 0; i--)
                if (list.Items[i].GroupName == Group) list.Items.RemoveAt(i);

            foreach (var entry in RecentDocuments.Read())
            {
                var arguments = RecentShortcut.Arguments(entry.Path);
                if (previous.TryGetValue(arguments, out var item))
                {
                    if (item.RemovedByUser) continue;
                }
                else
                {
                    item = JumpListItem.CreateWithArguments(arguments, entry.Name);
                    item.GroupName = Group;
                }
                item.DisplayName = entry.Name;
                item.Description = entry.Folder;
                list.Items.Add(item);
            }
            await list.SaveAsync();
        }
        finally { gate.Release(); }
    }
}
