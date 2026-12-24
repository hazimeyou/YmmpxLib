using YmmpxLibV2;

internal static class LinkExample
{
    // Use the revision that the user actually reviewed.
    internal static async Task PublishAsync(SharedDataStore store, string input, string output, string reference,
        Func<IReadOnlyList<DependencyInfo>, Guid> select, Func<SourcePreview, bool> approve)
    {
        var catalog = await store.LoadCatalogAsync();
        var settings = await store.LoadSettingsAsync();
        var choice = new SourceChoice(reference, SourceMode.LinkOnly, select(catalog.Value),
            SourceProvider.AuthorSite, SourceFields.Identity);
        await YmmpxV2Writer.WriteWithSourcesAsync(new(input, output) { SourceCatalogRevision = catalog.Revision },
            store, settings.Value, [choice], approve);
    }

    internal static async Task RecoverAsync(YmmpxExtractionResult extracted, SharedSettings local,
        string linkId, Func<ResourceRecoverySearch, string[]> select,
        Func<IReadOnlyList<ResourceRecoveryChange>, bool> approve, string newProject)
    {
        var project = extracted.Resolution.Project;
        var search = await extracted.Package.Sources.FindAsync(linkId, project, local);
        var paths = select(search);
        if (paths.Length == 0) return;
        var plan = ResourceRecoveryPlan.Create(project, [search.Select(paths)]);
        if (approve(plan.Changes)) await plan.SaveCopyAsync(newProject);
    }
}
