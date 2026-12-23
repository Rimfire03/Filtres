using System.ComponentModel.DataAnnotations.Schema;
using FiltresApp.Core.Services;

namespace FiltresApp.Core.Models;

/// <summary>
/// Filtre à périodicité mensuelle fixe : G4 plissé, G4 plan, G3, Charbon.
/// Correspond aux feuilles Excel "Filtres G4 plissés", "Filtres G4 plan", "Filtres G3", "Charbon".
/// </summary>
public class PeriodicFilter : ISiteScoped
{
    /// <summary>Site auquel appartient la ligne (module MultiSite, voir <see cref="Site"/>).</summary>
    public int SiteId { get; set; }

    public int Id { get; set; }
    public FilterCategory Category { get; set; }

    /// <summary>Vue (menu « Changement filtre périodique ») à laquelle appartient le filtre ; renseignée pour tous
    /// les filtres depuis la migration 27 (voir <see cref="PeriodicView"/>).</summary>
    public int? PeriodicViewId { get; set; }
    public PeriodicView? PeriodicView { get; set; }

    /// <summary>Nom de la centrale d'air (G4 plissé) ou emplacement de l'appareil (G4 plan, G3, Charbon).</summary>
    public string Location { get; set; } = string.Empty;

    public string Dimension { get; set; } = string.Empty;

    /// <summary>Type de média : ex "MEDIA PLISSE G4", "A LAVER", "cousu sur fil d'acier", "Charbon".</summary>
    public string MediaType { get; set; } = string.Empty;

    public int QuantityInPlace { get; set; }

    /// <summary>Liste des mois (1-12) où le filtre doit être changé, stockée en texte "/1/3/5/7/9/11/".</summary>
    public string Periodicity { get; set; } = string.Empty;

    /// <summary>Uniquement pour Charbon : compteur d'heures.</summary>
    public int? HourCounter { get; set; }

    /// <summary>Commentaire libre, affiché en dernière colonne de la grille (voir README).</summary>
    public string? Commentaire { get; set; }

    /// <summary>Couleur de ligne (clic droit sur la grille), référence libre vers <see cref="RowColor.Id"/>
    /// (voir Paramètres, "Couleurs de ligne") - null si aucune couleur choisie.</summary>
    public int? RowColorId { get; set; }

    /// <summary>Uniquement pertinent pour G4 plissé : quand activé, le filtre est changé tous les 15
    /// jours (deux fois plus souvent que le rythme habituel), et le besoin calculé par
    /// <see cref="Services.OrderNeedCalculationService"/> pour ce filtre est doublé.</summary>
    public bool ChangedEvery15Days { get; set; }

    public List<FilterReplacement> Replacements { get; set; } = new();

    [NotMapped]
    public DateOnly? NextDueDate => MaintenanceScheduleService.GetNextDueDate(this, DateOnly.FromDateTime(DateTime.Today));

    [NotMapped]
    public DateOnly? LastDoneDate => MaintenanceScheduleService.GetLastReplacementDate(this);

    /// <summary>Filtre lavable (dimension contenant "laver") : pas de remplacement ni de rattachement.</summary>
    [NotMapped]
    public bool IsWashable => Dimension?.Contains("laver", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Famille déduite de la dimension, utilisée pour regrouper les filtres G3 (écran et export
    /// Excel) : à laver, à remplacer (dimension lisible) ou sans dimension.</summary>
    [NotMapped]
    public string DimensionFamilyLabel => IsWashable
        ? "Filtres à laver"
        : DimensionFormatService.Normalize(Dimension) is not null ? "Filtres à remplacer" : "Sans dimension";

    /// <summary>Ordre d'affichage des groupes de <see cref="DimensionFamilyLabel"/> (écran G3) : filtres
    /// à remplacer en premier, puis à laver, puis sans dimension.</summary>
    [NotMapped]
    public int DimensionFamilyRank => IsWashable ? 1 : DimensionFormatService.Normalize(Dimension) is not null ? 0 : 2;

    [NotMapped]
    public string PeriodicityDisplay => string.Join("/", GetPeriodicityMonths()) + (EveryOtherYearStart is int y ? $" (années {(y % 2 == 0 ? "paires" : "impaires")})" : "");

    /// <summary>« Tous les 2 ans » : année de référence, stockée dans <see cref="Periodicity"/> en « /3/@2027 ». Null : chaque année.</summary>
    [NotMapped]
    public int? EveryOtherYearStart => ParseStartYear(Periodicity);

    /// <summary>La périodicité actuelle prévoit-elle des changements cette année-là ?</summary>
    public bool IsDueYear(int year) => IsDueYear(Periodicity, year);

    private static bool IsDueYear(string text, int year) => ParseStartYear(text) is not int start || (year - start) % 2 == 0;

    private static int? ParseStartYear(string? text)
    {
        var at = text?.IndexOf('@') ?? -1;
        return at >= 0 && int.TryParse(text![(at + 1)..], out var year) ? year : null;
    }

    public List<int> GetPeriodicityMonths() => ParseMonths(Periodicity);

    /// <summary>Anciennes périodicités, une par ligne « aaaamm=/1/4/ » : la périodicité indiquée vaut pour tous les mois
    /// strictement antérieurs à aaaamm. Évite qu'un changement de périodicité réécrive le passé et le mois en cours.</summary>
    public string PeriodicityHistory { get; set; } = string.Empty;

    /// <summary>Périodicité en vigueur pour un mois donné : l'ancienne si le mois précède un changement de périodicité,
    /// sinon l'actuelle.</summary>
    public List<int> GetPeriodicityMonths(int year, int month)
    {
        var key = year * 100 + month;
        string? found = null;
        var foundKey = int.MaxValue;
        foreach (var line in PeriodicityHistory.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = line.Trim().Split('=', 2);
            if (p.Length == 2 && int.TryParse(p[0], out var until) && key < until && until < foundKey)
                (found, foundKey) = (p[1], until);
        }
        var text = found ?? Periodicity;
        return IsDueYear(text, year) ? ParseMonths(text) : new List<int>();
    }

    /// <summary>À appeler quand la périodicité vient d'être modifiée (ancienne valeur en paramètre) : le mois en cours et
    /// les mois passés gardent l'ancienne périodicité, la nouvelle s'applique à partir du mois suivant.</summary>
    public void RecordPeriodicityChange(string oldPeriodicity, DateOnly today)
    {
        if (ParseMonths(oldPeriodicity).SequenceEqual(GetPeriodicityMonths())
            && ParseStartYear(oldPeriodicity) % 2 == EveryOtherYearStart % 2) return;
        var next = today.AddMonths(1);
        var prefix = $"{next.Year * 100 + next.Month}=";
        // Déjà modifiée ce mois-ci : la toute première ancienne valeur reste celle du passé.
        if (PeriodicityHistory.Split('\n').Any(l => l.StartsWith(prefix, StringComparison.Ordinal))) return;
        PeriodicityHistory = string.Join('\n', PeriodicityHistory.Split('\n', StringSplitOptions.RemoveEmptyEntries).Append(prefix + oldPeriodicity));
    }

    private static List<int> ParseMonths(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<int>();
        return text.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s, out var m) ? m : 0)
            .Where(m => m is >= 1 and <= 12)
            .Distinct()
            .OrderBy(m => m)
            .ToList();
    }

    public static string FormatPeriodicityMonths(IEnumerable<int> months, int? everyOtherYearStart = null)
    {
        var distinct = months.Where(m => m is >= 1 and <= 12).Distinct().OrderBy(m => m).ToList();
        if (distinct.Count == 0) return string.Empty;
        return "/" + string.Join("/", distinct) + "/" + (everyOtherYearStart is int y ? $"@{y}" : "");
    }
}
