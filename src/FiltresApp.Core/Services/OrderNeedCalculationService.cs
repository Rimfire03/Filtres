using FiltresApp.Core.Models;

namespace FiltresApp.Core.Services;

/// <summary>
/// Reproduit le calcul du besoin semestriel de commande des feuilles Excel d'origine (G4 plissés,
/// G4 plan, G3, Charbon), colonnes "BESOIN POUR septembre" / "BESOIN POUR mars" :
/// formule <c>=(COUNTA(fenêtre des colonnes "changement prévu en [mois]")+1)*Qté en place</c>.
///
/// Fenêtres vérifiées sur le classeur source (feuille "Filtres G4 plissés", ligne 5) :
/// - BESOIN POUR septembre (inventaire du 15/07 au 31/07) : COUNTA(AD,AG,AJ,AM,AP,I,L,O) où les colonnes
///   correspondent, par pas de 3 à partir de la colonne I, aux mois août à mars de l'année suivante
///   (colonnes "changement prévu en [mois]" août, sept, oct, nov, déc, jan, fév, mars).
/// - BESOIN POUR mars (inventaire du 15/01 au 31/01) : COUNTA(L,O,R,U,X,AA,AD,AG), soit les mois
///   février à septembre de la même année.
/// Les deux fenêtres se chevauchent volontairement (marge de sécurité de l'Excel d'origine) ; le nombre
/// compté est le nombre d'échéances de la périodicité du filtre tombant dans la fenêtre, +1 (le "+1"
/// correspond au changement courant/en cours, en plus des échéances à venir), multiplié par la quantité
/// en place.
/// </summary>
public static class OrderNeedCalculationService
{
    // Fenêtres d'origine (livraisons en septembre et mars, 2 mois de marge), maintenant calculées par
    // OrderNeedSettings.Window selon le réglage du site : août à mars pour septembre, février à septembre pour mars.

    public static int NeedForFilter(PeriodicFilter filter, int[] window)
    {
        // Année de chaque mois de la fenêtre (utile au « tous les 2 ans ») : la livraison est la prochaine à venir.
        var today = DateTime.Today;
        var delivery = window[0] % 12 + 1; // la fenêtre commence le mois qui précède la livraison
        var year = today.Year + (delivery < today.Month ? 1 : 0) - (delivery == 1 ? 1 : 0);
        var months = filter.GetPeriodicityMonths();
        var count = 0;
        for (var i = 0; i < window.Length; i++)
        {
            if (i > 0 && window[i] < window[i - 1]) year++;
            if (months.Contains(window[i]) && filter.IsDueYear(year)) count++;
        }
        var need = (count + 1) * filter.QuantityInPlace;
        // Option "Changé tous les 15 jours" (G4 plissé) : le filtre est changé deux fois plus souvent
        // que sa périodicité habituelle ne le suggère, donc le besoin est doublé.
        return filter.ChangedEvery15Days ? need * 2 : need;
    }

    /// <summary>Mode « inventaire à chaque changement » : un changement + la marge en % d'un changement, arrondi au-dessus.</summary>
    private static int NeedEveryChange(IReadOnlyCollection<PeriodicFilter> filters, OrderNeedSettings s) =>
        (filters.Sum(f => f.QuantityInPlace) * (100 + s.SafetyPercent) + 99) / 100; // entier supérieur, calcul exact (pas de flottant)

    /// <summary>Besoins calculés (somme sur les filtres), dans l'ordre de <see cref="OrderNeedSettings.NeedHeaders"/> : un par livraison
    /// du réglage du site, ou un seul en mode inventaire à chaque changement.</summary>
    public static int[] ComputeNeeds(IReadOnlyCollection<PeriodicFilter> filters)
    {
        var s = OrderNeedSettings.Current;
        return s.Mode == OrderNeedMode.EveryChange
            ? [NeedEveryChange(filters, s)]
            : s.Deliveries.Select(d => { var window = s.Window(d); return filters.Sum(f => NeedForFilter(f, window)); }).ToArray();
    }
}
