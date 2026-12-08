using System.Collections.ObjectModel;
using CareerLiveryManager.Core.Models;
using CareerLiveryManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CareerLiveryManager.App.ViewModels;

/// <summary>
/// Shown for aircraft that have detected Career activities (Cargo Transport, Flightseeing...), or
/// several versions (the MD-11's passenger and freighter, GE and PW engines): a carousel of those
/// activities or versions, each showing whichever livery currently applies (the one this app
/// installed for it, or MSFS's own default) so the user can pick which one to customize next.
/// </summary>
public sealed partial class AircraftDetailViewModel : ObservableObject
{
    public event EventHandler<AircraftActivityInfo>? ActivityChosen;

    /// <summary>A version was picked; "All versions" is passed too (<see cref="AircraftVariantInfo.IsAllVersions"/>).</summary>
    public event EventHandler<AircraftVariantInfo>? VariantChosen;

    public event EventHandler? BackRequested;

    public AircraftInfo Aircraft { get; }

    /// <summary>The cards: <see cref="AircraftActivityInfo"/> items, or <see cref="AircraftVariantInfo"/>
    /// items for an aircraft with versions and no activities.</summary>
    public ObservableCollection<object> Slots { get; } = new();

    public bool ShowsVariants { get; }

    public string HeaderLabel => ShowsVariants ? "AIRCRAFT VERSIONS" : "CAREER ACTIVITIES";

    public string Explanation => ShowsVariants
        ? "This aircraft comes in several versions, and a livery is made for one of them. Pick a version to give it its own livery, or \"All versions\" for one livery everywhere. A version's own livery wins over the \"All versions\" one."
        : "This aircraft has a different livery per Career activity. Pick one below to customize it - the others stay as they are.";

    public AircraftDetailViewModel(AircraftInfo aircraft, InstalledPackagesManager installedPackagesManager, AppConfig config)
    {
        Aircraft = aircraft;
        ShowsVariants = !aircraft.HasActivities && aircraft.HasVariants;

        var allInstalled = installedPackagesManager.List(config.CommunityPath)
            .Where(p => string.Equals(p.AircraftSimObjectName, aircraft.SimObjectName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (ShowsVariants)
        {
            foreach (var variant in aircraft.Variants)
            {
                var package = variant.IsAllVersions
                    ? allInstalled.FirstOrDefault(p => !p.HasActivity && !p.HasVariant)
                    : allInstalled.FirstOrDefault(p => string.Equals(p.VariantKey, variant.Key, StringComparison.Ordinal));
                variant.IsInstalled = package is not null;
                variant.InstalledThumbnailPath = package?.ThumbnailPath;
                Slots.Add(variant);
            }

            return;
        }

        var installed = allInstalled
            .Where(p => p.HasActivity)
            .ToDictionary(p => p.ActivityKey, StringComparer.OrdinalIgnoreCase);
        var standardRecipePackage = allInstalled.FirstOrDefault(p => !p.HasActivity);

        foreach (var activity in aircraft.Activities)
        {
            var package = activity.UsesStandardRecipe
                ? standardRecipePackage
                : installed.GetValueOrDefault(activity.ActivityKey);
            if (package is not null)
            {
                activity.IsInstalled = true;
                activity.InstalledThumbnailPath = package.ThumbnailPath;
            }

            Slots.Add(activity);
        }
    }

    [RelayCommand]
    private void Choose(object? slot)
    {
        switch (slot)
        {
            case AircraftActivityInfo activity:
                ActivityChosen?.Invoke(this, activity);
                break;
            case AircraftVariantInfo variant:
                VariantChosen?.Invoke(this, variant);
                break;
        }
    }

    [RelayCommand]
    private void Back() => BackRequested?.Invoke(this, EventArgs.Empty);
}
