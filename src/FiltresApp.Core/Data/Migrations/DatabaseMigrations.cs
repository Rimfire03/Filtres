using FiltresApp.Core.Models;
using FiltresApp.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FiltresApp.Core.Data.Migrations;

/// <summary>Étapes de mise à jour du schéma, appliquées par <see cref="DbContextFactory.EnsureDatabaseUpToDate"/>.</summary>
internal static class DatabaseMigrations
{
    /// <summary>Migrations du schéma, dans l'ordre. La version atteinte est enregistrée dans la base
    /// (<c>PRAGMA user_version</c>) : au lancement, le poste rédacteur applique uniquement celles qui
    /// manquent. Règles : ne jamais modifier ni renuméroter une migration publiée, toujours en ajouter
    /// une nouvelle à la fin, et écrire les données en SQL brut (le modèle EF évolue, pas la migration).
    /// Les migrations 1 à 5 reprennent les mises à jour appliquées avant l'existence de ce système ;
    /// elles sont idempotentes car les bases existantes les ont déjà (en partie) reçues.</summary>
    internal static readonly (int Version, string Description, Action<FiltresDbContext> Apply)[] All =
    {
        (1, "Rattachement filtres / lignes de commande", EnsureOrderLinePeriodicFilterTable),
        (2, "Fusion Inventaire / Commande", ctx =>
        {
            EnsureInventoryOrderMergeSchema(ctx);
            MigrateInventoryLinesIntoOrderLines(ctx);
        }),
        (3, "Familles K7", ctx =>
        {
            EnsureK7FamilySchema(ctx);
            K7FamilyReconstructionService.ReconstructIfNeeded(ctx);
        }),
        (4, "Suppression « pour devis » et « filtres à refacturer »", RemovePourDevisAndRefacturingData),
        (5, "Option « changé tous les 15 jours »", EnsureChangedEvery15DaysColumn),
        (6, "Colonne Destination (Commande / Inventaire)", EnsureOrderLineDestinationColumn),
        (7, "Suppression de la colonne Unité (Inventaire) et de son contenu", DropOrderLineUniteColumn),
        (8, "Colonne Inventaire (écran Inventaire)", AddOrderLineInventaireColumn),
        (9, "Familles des écrans Inventaire et Commande", AddOrderFamilies),
        (10, "Colonne Type des filtres F7 à H13", AddOpacimetricFilterTypeColumn),
        (11, "Choix manuel de la famille (Inventaire / Commande)", AddOrderLineFamilyOverrideColumn),
        (12, "Besoin saisi (Commande, familles hors G4 / G3)", AddOrderLineManualNeedColumn),
        (13, "Logo de l'entreprise (stockage dans la base)", AddSharedAssetsTable),
        (14, "Familles des filtres F7 à H13", AddOpacimetricFamilies),
        (15, "Rattachement des filtres F7 à H13 à Commande / Inventaire", AddOrderLineOpacimetricFilters),
        (16, "Familles Commande / Inventaire : Type des filtres F7 à H13 au lieu de « Filtres F7 à H13 »", AddOrderLineFamilyOverrideTypeColumn),
        (17, "Suppression de la fonctionnalité Filtres F7 à H13", RemoveOpacimetricFeature),
        (18, "Menu dépliant « Filtres F7 à H14 » : variétés de filtres créées librement", AddDynamicFilterSchema),
        (19, "Colonne Commentaire (écrans de filtres)", AddFilterCommentaireColumns),
        (20, "Colorisation des lignes (filtres, K7, Commande, Inventaire)", AddRowColorSchema),
        (21, "Suppression du champ Notes (écrans de filtres, inutilisé hors édition)", RemoveFilterNotesColumns),
        (22, "Suppression du champ Référence Liste K7 (écran Filtres G3)", RemoveK7ReferenceColumn),
        (23, "Modules activables « Courroies » et « Roulements » (menu Paramètres)", AddBeltAndBearingSchema),
        (24, "Colonnes Type, Type de courroies et Réf. roulement en majuscules", UppercaseTypeAndReferenceColumns),
        (25, "Courroies : quantités soufflage / extraction et choix de la fonction changée", AddBeltFunctionColumns),
        (26, "Courroies : type (référence) distinct pour le soufflage et l'extraction", AddBeltFunctionTypeColumns),
        (27, "Menus « Changement filtre périodique » / « Changement sur encrassement » : vues, titres, icônes", AddPeriodicViewsAndMenuEntries),
        (28, "Compteur d'heures de fonctionnement à la réalisation (option par vue)", AddOperatingHoursColumns),
        (29, "Module MultiSite : table des sites et rattachement des données à un site", AddSites),
        (30, "Module Suivi ZAC : pièces, contrôles et fichiers joints", AddZacSchema),
        (31, "Module Suivi ZAC : valeurs mesurées d'un contrôle", AddZacMeasurements),
        (32, "Module Suivi ZAC : spécification et résultat texte des valeurs (import de rapport)", AddZacMeasurementSpecification),
        (33, "Coefficient de charge par vue de changement de filtre périodique", AddPeriodicViewLoadCoefficient),
        (34, "Filtres G3 à laver déplacés dans une vue dédiée", MoveWashableG3FiltersToOwnView),
        (35, "Historique des périodicités de changement des filtres", AddPeriodicityHistory),
    };

    /// <summary>Nom de la vue qui reçoit les filtres G3 « à laver ».</summary>
    internal const string WashableViewName = "Filtres G3 à laver";

    /// <summary>Pour chaque site ayant des filtres G3 dont la dimension contient « laver » : crée la vue « Filtres G3 à laver »
    /// (vue libre, coefficient de charge 1) et y rattache ces filtres. Leurs remplacements (historique) restent liés au filtre,
    /// donc conservés. Code portable (LINQ), utilisé aussi pour les serveurs. Idempotent.</summary>
    private static void MoveWashableG3FiltersToOwnView(FiltresDbContext ctx)
    {
        var washable = ctx.PeriodicFilters.IgnoreQueryFilters()
            .Where(f => f.Category == FilterCategory.G3 && f.Dimension.ToLower().Contains("laver"))
            .ToList();
        foreach (var bySite in washable.GroupBy(f => f.SiteId))
        {
            var siteId = bySite.Key;
            var view = ctx.PeriodicViews.IgnoreQueryFilters().FirstOrDefault(v => v.SiteId == siteId && v.Nom == WashableViewName);
            if (view is null)
            {
                var g3 = ctx.PeriodicViews.IgnoreQueryFilters().FirstOrDefault(v => v.SiteId == siteId && v.Category == FilterCategory.G3);
                var order = (ctx.PeriodicViews.IgnoreQueryFilters().Where(v => v.SiteId == siteId).Max(v => (int?)v.Ordre) ?? -1) + 1;
                view = new PeriodicView
                {
                    SiteId = siteId, Nom = WashableViewName, Icon = g3?.Icon ?? PeriodicView.DefaultIcon, Ordre = order,
                    LocationLabel = g3?.LocationLabel ?? PeriodicView.DefaultLocationLabel, Category = null, LoadCoefficient = 1.0
                };
                ctx.PeriodicViews.Add(view);
                ctx.SaveChanges();
            }
            foreach (var f in bySite)
            {
                f.PeriodicViewId = view.Id;
                f.Category = FilterCategory.Custom;
            }
            ctx.SaveChanges();
        }
        ctx.ChangeTracker.Clear();
    }

    /// <summary>Colonne « LoadCoefficient » des vues de changement de filtre périodique (1 par défaut). Idempotent.</summary>
    private static void AddPeriodicViewLoadCoefficient(FiltresDbContext ctx)
    {
        if (!SchemaInspector.GetColumns(ctx, "PeriodicViews").Contains("LoadCoefficient"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "PeriodicViews" ADD COLUMN "LoadCoefficient" REAL NOT NULL DEFAULT 1;""");
    }

    /// <summary>Équivalent serveur de <see cref="AddPeriodicViewLoadCoefficient"/>. Idempotent.</summary>
    private static void AddPeriodicViewLoadCoefficientServer(FiltresDbContext ctx)
    {
        if (ServerSql.ColumnExists(ctx, "PeriodicViews", "LoadCoefficient")) return;
        ctx.Database.ExecuteSqlRaw(ctx.Provider switch
        {
            DatabaseProvider.PostgreSql => """ALTER TABLE "PeriodicViews" ADD COLUMN "LoadCoefficient" double precision NOT NULL DEFAULT 1;""",
            DatabaseProvider.MariaDb => "ALTER TABLE `PeriodicViews` ADD COLUMN `LoadCoefficient` double NOT NULL DEFAULT 1;",
            _ => "ALTER TABLE [PeriodicViews] ADD [LoadCoefficient] float NOT NULL DEFAULT 1;"
        });
    }

    /// <summary>Anciennes périodicités d'un filtre (voir <see cref="PeriodicFilter.PeriodicityHistory"/>). Idempotent.</summary>
    private static void AddPeriodicityHistory(FiltresDbContext ctx)
    {
        if (!SchemaInspector.GetColumns(ctx, "PeriodicFilters").Contains("PeriodicityHistory"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "PeriodicFilters" ADD COLUMN "PeriodicityHistory" TEXT NOT NULL DEFAULT '';""");
    }

    /// <summary>Équivalent serveur de <see cref="AddPeriodicityHistory"/>. Idempotent.</summary>
    private static void AddPeriodicityHistoryServer(FiltresDbContext ctx)
    {
        if (ServerSql.ColumnExists(ctx, "PeriodicFilters", "PeriodicityHistory")) return;
        ctx.Database.ExecuteSqlRaw(ctx.Provider switch
        {
            DatabaseProvider.PostgreSql => """ALTER TABLE "PeriodicFilters" ADD COLUMN "PeriodicityHistory" text NOT NULL DEFAULT '';""",
            DatabaseProvider.MariaDb => "ALTER TABLE `PeriodicFilters` ADD COLUMN `PeriodicityHistory` varchar(2000) NOT NULL DEFAULT '';",
            _ => "ALTER TABLE [PeriodicFilters] ADD [PeriodicityHistory] nvarchar(max) NOT NULL DEFAULT '';"
        });
    }

    /// <summary>Colonnes « Specification » et « TextValue » des valeurs mesurées (import d'un rapport de qualification).
    /// Idempotent.</summary>
    private static void AddZacMeasurementSpecification(FiltresDbContext ctx)
    {
        var columns = SchemaInspector.GetColumns(ctx, "ZacMeasurements");
        if (!columns.Contains("Specification"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "ZacMeasurements" ADD COLUMN "Specification" TEXT NULL;""");
        if (!columns.Contains("TextValue"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "ZacMeasurements" ADD COLUMN "TextValue" TEXT NULL;""");
    }

    /// <summary>Équivalent serveur de <see cref="AddZacMeasurementSpecification"/>. Idempotent.</summary>
    private static void AddZacMeasurementSpecificationServer(FiltresDbContext ctx)
    {
        var p = ctx.Provider;
        foreach (var column in new[] { "Specification", "TextValue" })
        {
            if (ServerSql.ColumnExists(ctx, "ZacMeasurements", column)) continue;
            ctx.Database.ExecuteSqlRaw(p switch
            {
                DatabaseProvider.PostgreSql => $"""ALTER TABLE "ZacMeasurements" ADD COLUMN "{column}" text NULL;""",
                DatabaseProvider.MariaDb => $"ALTER TABLE `ZacMeasurements` ADD COLUMN `{column}` longtext NULL;",
                _ => $"ALTER TABLE [ZacMeasurements] ADD [{column}] nvarchar(max) NULL;"
            });
        }
    }

    /// <summary>Tables dont les lignes appartiennent à un site (module MultiSite, voir <see cref="ISiteScoped"/>).</summary>
    internal static readonly string[] SiteScopedTables =
    {
        "PeriodicViews", "PeriodicFilters", "FilterReplacements", "FilterVarieties", "DynamicFilterFamilies", "DynamicFilters",
        "DynamicFilterReplacements", "K7Families", "K7Locations", "InventoryLines", "OrderLines", "OrderLinePeriodicFilters",
        "OrderLineDynamicFilters", "BeltFamilies", "Belts", "BeltReplacements", "BearingFamilies", "BearingUnits", "BearingReplacements"
    };

    /// <summary>Module MultiSite : table "Sites", site 1 (« Site principal ») et colonne SiteId (= 1) sur chaque table propre à un site, de sorte que les données existantes appartiennent au site principal. Idempotent.</summary>
    private static void AddSites(FiltresDbContext ctx)
    {
        ctx.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "Sites" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Sites" PRIMARY KEY AUTOINCREMENT,
                "Nom" TEXT NOT NULL,
                "Ordre" INTEGER NOT NULL DEFAULT 0
            );
            """);
        ctx.Database.ExecuteSqlRaw("""INSERT INTO "Sites" ("Id", "Nom", "Ordre") SELECT 1, {0}, 0 WHERE NOT EXISTS (SELECT 1 FROM "Sites");""", Site.DefaultName);
        foreach (var table in SiteScopedTables)
            if (!SchemaInspector.GetColumns(ctx, table).Contains("SiteId"))
                ctx.Database.ExecuteSqlRaw($"""ALTER TABLE "{table}" ADD COLUMN "SiteId" INTEGER NOT NULL DEFAULT 1;""");
    }

    /// <summary>Dernière version de <see cref="All"/> déjà contenue dans le schéma créé directement par EF Core sur
    /// un serveur (PostgreSQL, MariaDB/MySQL, SQL Server) : les bases serveur naissent au dernier schéma et
    /// n'ont jamais besoin des migrations SQLite ci-dessus.</summary>
    internal const int ServerBaselineVersion = 28;

    /// <summary>Mises à jour du schéma des bases serveur, pour les versions au-delà de
    /// <see cref="ServerBaselineVersion"/>. RÈGLE : toute nouvelle migration ajoutée à <see cref="All"/> doit avoir ici
    /// une entrée de même numéro (corps vide si le changement est sans effet sur le schéma), écrite en code portable
    /// (LINQ / <see cref="ServerSql"/>, pas de PRAGMA ni de syntaxe propre à un moteur). Sinon le démarrage
    /// sur serveur échoue explicitement plutôt que de laisser le schéma diverger.</summary>
    internal static readonly (int Version, string Description, Action<FiltresDbContext> Apply)[] ServerMigrations =
    {
        (29, "Module MultiSite : table des sites et rattachement des données à un site", AddSitesServer),
        (30, "Module Suivi ZAC : pièces, contrôles et fichiers joints", AddZacSchemaServer),
        (31, "Module Suivi ZAC : valeurs mesurées d'un contrôle", AddZacMeasurementsServer),
        (32, "Module Suivi ZAC : spécification et résultat texte des valeurs (import de rapport)", AddZacMeasurementSpecificationServer),
        (33, "Coefficient de charge par vue de changement de filtre périodique", AddPeriodicViewLoadCoefficientServer),
        (34, "Filtres G3 à laver déplacés dans une vue dédiée", MoveWashableG3FiltersToOwnView),
        (35, "Historique des périodicités de changement des filtres", AddPeriodicityHistoryServer),
    };

    /// <summary>Valeurs mesurées d'un contrôle du module « Suivi ZAC ». Idempotent.</summary>
    private static void AddZacMeasurements(FiltresDbContext ctx)
    {
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "ZacMeasurements" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_ZacMeasurements" PRIMARY KEY AUTOINCREMENT,
                "SiteId" INTEGER NOT NULL DEFAULT 1,
                "ZacControlId" INTEGER NOT NULL,
                "Name" TEXT NOT NULL DEFAULT '',
                "Value" TEXT NULL,
                "Unit" TEXT NULL,
                "IsConform" INTEGER NULL,
                CONSTRAINT "FK_ZacMeasurements_ZacControls_ZacControlId" FOREIGN KEY ("ZacControlId") REFERENCES "ZacControls" ("Id") ON DELETE CASCADE
            );
            """);
        ctx.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_ZacMeasurements_ZacControlId" ON "ZacMeasurements" ("ZacControlId");""");
    }

    /// <summary>Équivalent serveur de <see cref="AddZacMeasurements"/>. Idempotent.</summary>
    private static void AddZacMeasurementsServer(FiltresDbContext ctx)
    {
        ctx.Database.ExecuteSqlRaw(ctx.Provider switch
        {
            DatabaseProvider.PostgreSql => """CREATE TABLE IF NOT EXISTS "ZacMeasurements" ("Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "SiteId" integer NOT NULL DEFAULT 1, "ZacControlId" integer NOT NULL REFERENCES "ZacControls" ("Id") ON DELETE CASCADE, "Name" text NOT NULL DEFAULT '', "Value" numeric NULL, "Unit" text NULL, "IsConform" boolean NULL);""",
            DatabaseProvider.MariaDb => "CREATE TABLE IF NOT EXISTS `ZacMeasurements` (`Id` int NOT NULL AUTO_INCREMENT PRIMARY KEY, `SiteId` int NOT NULL DEFAULT 1, `ZacControlId` int NOT NULL, `Name` longtext NOT NULL, `Value` decimal(65,30) NULL, `Unit` longtext NULL, `IsConform` tinyint(1) NULL, CONSTRAINT `FK_ZacMeasurements_ZacControls` FOREIGN KEY (`ZacControlId`) REFERENCES `ZacControls` (`Id`) ON DELETE CASCADE);",
            _ => "IF OBJECT_ID(N'ZacMeasurements', N'U') IS NULL CREATE TABLE [ZacMeasurements] ([Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY, [SiteId] int NOT NULL DEFAULT 1, [ZacControlId] int NOT NULL CONSTRAINT [FK_ZacMeasurements_ZacControls] REFERENCES [ZacControls] ([Id]) ON DELETE CASCADE, [Name] nvarchar(max) NOT NULL DEFAULT N'', [Value] decimal(38,10) NULL, [Unit] nvarchar(max) NULL, [IsConform] bit NULL);"
        });
    }

    /// <summary>Module « Suivi ZAC » : types (familles), pièces, contrôles et fichiers joints. Idempotent. Les tables
    /// portent directement la colonne SiteId (module MultiSite) : elles ne figurent donc pas dans
    /// <see cref="SiteScopedTables"/>, que seule la migration 29 parcourt.</summary>
    private static void AddZacSchema(FiltresDbContext ctx)
    {
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "ZacFamilies" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_ZacFamilies" PRIMARY KEY AUTOINCREMENT,
                "SiteId" INTEGER NOT NULL DEFAULT 1,
                "Nom" TEXT NOT NULL
            );
            """);
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "ZacItems" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_ZacItems" PRIMARY KEY AUTOINCREMENT,
                "SiteId" INTEGER NOT NULL DEFAULT 1,
                "Location" TEXT NOT NULL DEFAULT '',
                "IntervalMonths" INTEGER NOT NULL DEFAULT 12,
                "NextControlDate" TEXT NULL,
                "Commentaire" TEXT NULL,
                "RowColorId" INTEGER NULL,
                "ZacFamilyId" INTEGER NULL,
                CONSTRAINT "FK_ZacItems_ZacFamilies_ZacFamilyId" FOREIGN KEY ("ZacFamilyId") REFERENCES "ZacFamilies" ("Id") ON DELETE SET NULL
            );
            """);
        ctx.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_ZacItems_ZacFamilyId" ON "ZacItems" ("ZacFamilyId");""");
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "ZacControls" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_ZacControls" PRIMARY KEY AUTOINCREMENT,
                "SiteId" INTEGER NOT NULL DEFAULT 1,
                "ZacItemId" INTEGER NOT NULL,
                "DateChanged" TEXT NULL,
                "Comment" TEXT NULL,
                CONSTRAINT "FK_ZacControls_ZacItems_ZacItemId" FOREIGN KEY ("ZacItemId") REFERENCES "ZacItems" ("Id") ON DELETE CASCADE
            );
            """);
        ctx.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_ZacControls_ZacItemId" ON "ZacControls" ("ZacItemId");""");
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "ZacAttachments" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_ZacAttachments" PRIMARY KEY AUTOINCREMENT,
                "SiteId" INTEGER NOT NULL DEFAULT 1,
                "ZacControlId" INTEGER NOT NULL,
                "FileName" TEXT NOT NULL DEFAULT '',
                "OriginalSize" INTEGER NOT NULL DEFAULT 0,
                "IsCompressed" INTEGER NOT NULL DEFAULT 0,
                "Data" BLOB NOT NULL,
                CONSTRAINT "FK_ZacAttachments_ZacControls_ZacControlId" FOREIGN KEY ("ZacControlId") REFERENCES "ZacControls" ("Id") ON DELETE CASCADE
            );
            """);
        ctx.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_ZacAttachments_ZacControlId" ON "ZacAttachments" ("ZacControlId");""");
    }

    /// <summary>Équivalent serveur de <see cref="AddZacSchema"/> (PostgreSQL, MariaDB/MySQL, SQL Server). Idempotent.</summary>
    private static void AddZacSchemaServer(FiltresDbContext ctx)
    {
        var p = ctx.Provider;
        string Sql(string pg, string maria, string mssql) => p switch
        {
            DatabaseProvider.PostgreSql => pg,
            DatabaseProvider.MariaDb => maria,
            _ => mssql
        };

        ctx.Database.ExecuteSqlRaw(Sql(
            """CREATE TABLE IF NOT EXISTS "ZacFamilies" ("Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "SiteId" integer NOT NULL DEFAULT 1, "Nom" text NOT NULL);""",
            "CREATE TABLE IF NOT EXISTS `ZacFamilies` (`Id` int NOT NULL AUTO_INCREMENT PRIMARY KEY, `SiteId` int NOT NULL DEFAULT 1, `Nom` longtext NOT NULL);",
            "IF OBJECT_ID(N'ZacFamilies', N'U') IS NULL CREATE TABLE [ZacFamilies] ([Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY, [SiteId] int NOT NULL DEFAULT 1, [Nom] nvarchar(max) NOT NULL);"));

        ctx.Database.ExecuteSqlRaw(Sql(
            """CREATE TABLE IF NOT EXISTS "ZacItems" ("Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "SiteId" integer NOT NULL DEFAULT 1, "Location" text NOT NULL DEFAULT '', "IntervalMonths" integer NOT NULL DEFAULT 12, "NextControlDate" date NULL, "Commentaire" text NULL, "RowColorId" integer NULL, "ZacFamilyId" integer NULL REFERENCES "ZacFamilies" ("Id") ON DELETE SET NULL);""",
            "CREATE TABLE IF NOT EXISTS `ZacItems` (`Id` int NOT NULL AUTO_INCREMENT PRIMARY KEY, `SiteId` int NOT NULL DEFAULT 1, `Location` longtext NOT NULL, `IntervalMonths` int NOT NULL DEFAULT 12, `NextControlDate` date NULL, `Commentaire` longtext NULL, `RowColorId` int NULL, `ZacFamilyId` int NULL, CONSTRAINT `FK_ZacItems_ZacFamilies` FOREIGN KEY (`ZacFamilyId`) REFERENCES `ZacFamilies` (`Id`) ON DELETE SET NULL);",
            "IF OBJECT_ID(N'ZacItems', N'U') IS NULL CREATE TABLE [ZacItems] ([Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY, [SiteId] int NOT NULL DEFAULT 1, [Location] nvarchar(max) NOT NULL DEFAULT N'', [IntervalMonths] int NOT NULL DEFAULT 12, [NextControlDate] date NULL, [Commentaire] nvarchar(max) NULL, [RowColorId] int NULL, [ZacFamilyId] int NULL CONSTRAINT [FK_ZacItems_ZacFamilies] REFERENCES [ZacFamilies] ([Id]) ON DELETE SET NULL);"));

        ctx.Database.ExecuteSqlRaw(Sql(
            """CREATE TABLE IF NOT EXISTS "ZacControls" ("Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "SiteId" integer NOT NULL DEFAULT 1, "ZacItemId" integer NOT NULL REFERENCES "ZacItems" ("Id") ON DELETE CASCADE, "DateChanged" date NULL, "Comment" text NULL);""",
            "CREATE TABLE IF NOT EXISTS `ZacControls` (`Id` int NOT NULL AUTO_INCREMENT PRIMARY KEY, `SiteId` int NOT NULL DEFAULT 1, `ZacItemId` int NOT NULL, `DateChanged` date NULL, `Comment` longtext NULL, CONSTRAINT `FK_ZacControls_ZacItems` FOREIGN KEY (`ZacItemId`) REFERENCES `ZacItems` (`Id`) ON DELETE CASCADE);",
            "IF OBJECT_ID(N'ZacControls', N'U') IS NULL CREATE TABLE [ZacControls] ([Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY, [SiteId] int NOT NULL DEFAULT 1, [ZacItemId] int NOT NULL CONSTRAINT [FK_ZacControls_ZacItems] REFERENCES [ZacItems] ([Id]) ON DELETE CASCADE, [DateChanged] date NULL, [Comment] nvarchar(max) NULL);"));

        ctx.Database.ExecuteSqlRaw(Sql(
            """CREATE TABLE IF NOT EXISTS "ZacAttachments" ("Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "SiteId" integer NOT NULL DEFAULT 1, "ZacControlId" integer NOT NULL REFERENCES "ZacControls" ("Id") ON DELETE CASCADE, "FileName" text NOT NULL DEFAULT '', "OriginalSize" bigint NOT NULL DEFAULT 0, "IsCompressed" boolean NOT NULL DEFAULT false, "Data" bytea NOT NULL);""",
            "CREATE TABLE IF NOT EXISTS `ZacAttachments` (`Id` int NOT NULL AUTO_INCREMENT PRIMARY KEY, `SiteId` int NOT NULL DEFAULT 1, `ZacControlId` int NOT NULL, `FileName` longtext NOT NULL, `OriginalSize` bigint NOT NULL DEFAULT 0, `IsCompressed` tinyint(1) NOT NULL DEFAULT 0, `Data` longblob NOT NULL, CONSTRAINT `FK_ZacAttachments_ZacControls` FOREIGN KEY (`ZacControlId`) REFERENCES `ZacControls` (`Id`) ON DELETE CASCADE);",
            "IF OBJECT_ID(N'ZacAttachments', N'U') IS NULL CREATE TABLE [ZacAttachments] ([Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY, [SiteId] int NOT NULL DEFAULT 1, [ZacControlId] int NOT NULL CONSTRAINT [FK_ZacAttachments_ZacControls] REFERENCES [ZacControls] ([Id]) ON DELETE CASCADE, [FileName] nvarchar(max) NOT NULL DEFAULT N'', [OriginalSize] bigint NOT NULL DEFAULT 0, [IsCompressed] bit NOT NULL DEFAULT 0, [Data] varbinary(max) NOT NULL);"));
    }

    /// <summary>Équivalent serveur de <see cref="AddSites"/> (PostgreSQL, MariaDB/MySQL, SQL Server). Idempotent ; le site 1 est créé ensuite par DbContextFactory.</summary>
    private static void AddSitesServer(FiltresDbContext ctx)
    {
        var p = ctx.Provider;
        ctx.Database.ExecuteSqlRaw(p switch
        {
            DatabaseProvider.PostgreSql => """CREATE TABLE IF NOT EXISTS "Sites" ("Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, "Nom" text NOT NULL, "Ordre" integer NOT NULL DEFAULT 0);""",
            DatabaseProvider.MariaDb => "CREATE TABLE IF NOT EXISTS `Sites` (`Id` int NOT NULL AUTO_INCREMENT PRIMARY KEY, `Nom` longtext NOT NULL, `Ordre` int NOT NULL DEFAULT 0);",
            _ => "IF OBJECT_ID(N'Sites', N'U') IS NULL CREATE TABLE [Sites] ([Id] int IDENTITY(1,1) NOT NULL PRIMARY KEY, [Nom] nvarchar(max) NOT NULL, [Ordre] int NOT NULL DEFAULT 0);"
        });
        foreach (var table in SiteScopedTables)
        {
            if (ServerSql.ColumnExists(ctx, table, "SiteId")) continue;
            ctx.Database.ExecuteSqlRaw(p switch
            {
                DatabaseProvider.PostgreSql => $"""ALTER TABLE "{table}" ADD COLUMN "SiteId" integer NOT NULL DEFAULT 1;""",
                DatabaseProvider.MariaDb => $"ALTER TABLE `{table}` ADD COLUMN `SiteId` int NOT NULL DEFAULT 1;",
                _ => $"ALTER TABLE [{table}] ADD [SiteId] int NOT NULL DEFAULT 1;"
            });
        }
    }

    /// <summary>Mises à jour serveur à appliquer depuis <paramref name="fromVersion"/>.</summary>
    internal static IReadOnlyList<(int Version, string Description, Action<FiltresDbContext> Apply)> ServerPlan(int fromVersion)
    {
        var plan = new List<(int Version, string Description, Action<FiltresDbContext> Apply)>();
        foreach (var m in All.Where(m => m.Version > Math.Max(fromVersion, ServerBaselineVersion)))
        {
            var server = ServerMigrations.Where(s => s.Version == m.Version).ToList();
            if (server.Count == 0)
                throw new InvalidOperationException(
                    $"Mise à jour de base v{m.Version} ({m.Description}) sans équivalent pour les serveurs de bases de données (DatabaseMigrations.ServerMigrations).");
            plan.Add(server[0]);
        }
        return plan;
    }

    /// <summary>Option par vue « compteur d'heures » et valeur relevée sur chaque remplacement. Idempotent.</summary>
    private static void AddOperatingHoursColumns(FiltresDbContext ctx)
    {
        if (!SchemaInspector.GetColumns(ctx, "PeriodicViews").Contains("TracksOperatingHours"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "PeriodicViews" ADD COLUMN "TracksOperatingHours" INTEGER NOT NULL DEFAULT 0;""");
        if (!SchemaInspector.GetColumns(ctx, "FilterReplacements").Contains("OperatingHours"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "FilterReplacements" ADD COLUMN "OperatingHours" INTEGER NULL;""");
    }

    /// <summary>Menu « Changement filtre périodique » : une table de vues (les quatre d'origine G4 plissés, G4 plan, G3,
    /// Charbon, créées ici, plus celles que l'utilisateur ajoutera), rattachement de chaque filtre périodique à sa
    /// vue, table des titres / icônes / état par défaut des deux menus dépliants, et icône des variétés F7 à H14.
    /// Idempotent.</summary>
    private static void AddPeriodicViewsAndMenuEntries(FiltresDbContext ctx)
    {
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "PeriodicViews" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_PeriodicViews" PRIMARY KEY AUTOINCREMENT,
                "Nom" TEXT NOT NULL,
                "Icon" TEXT NOT NULL DEFAULT '🟦',
                "Ordre" INTEGER NOT NULL DEFAULT 0,
                "LocationLabel" TEXT NOT NULL DEFAULT 'Emplacement de l''appareil',
                "Category" INTEGER NULL
            );
            """);

        // Vues d'origine (une seule fois : repérées par leur catégorie).
        var builtIns = new (int Category, string Nom, string Icon, string Label)[]
        {
            (0, "Filtres G4 plissés", "🟦", "Nom de la centrale d''air"),
            (1, "Filtres G4 plan", "🟦", "Emplacement de l''appareil"),
            (2, "Filtres G3", "🟩", "Emplacement de l''appareil"),
            (3, "Charbon", "⬛", "Emplacement de l''appareil")
        };
        for (var i = 0; i < builtIns.Length; i++)
        {
            var b = builtIns[i];
            ctx.Database.ExecuteSqlRaw(
                $"""
                INSERT INTO "PeriodicViews" ("Nom", "Icon", "Ordre", "LocationLabel", "Category")
                SELECT '{b.Nom}', '{b.Icon}', {i}, '{b.Label}', {b.Category}
                WHERE NOT EXISTS (SELECT 1 FROM "PeriodicViews" WHERE "Category" = {b.Category});
                """);
        }

        var filterColumns = SchemaInspector.GetColumns(ctx, "PeriodicFilters");
        if (!filterColumns.Contains("PeriodicViewId"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "PeriodicFilters" ADD COLUMN "PeriodicViewId" INTEGER NULL REFERENCES "PeriodicViews" ("Id") ON DELETE SET NULL;""");
        ctx.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_PeriodicFilters_PeriodicViewId" ON "PeriodicFilters" ("PeriodicViewId");""");
        ctx.Database.ExecuteSqlRaw(
            """
            UPDATE "PeriodicFilters" SET "PeriodicViewId" = (SELECT "Id" FROM "PeriodicViews" WHERE "PeriodicViews"."Category" = "PeriodicFilters"."Category")
            WHERE "PeriodicViewId" IS NULL;
            """);

        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "MenuEntries" (
                "Key" TEXT NOT NULL CONSTRAINT "PK_MenuEntries" PRIMARY KEY,
                "Title" TEXT NOT NULL,
                "Icon" TEXT NOT NULL,
                "DefaultExpanded" INTEGER NOT NULL DEFAULT 1
            );
            """);
        ctx.Database.ExecuteSqlRaw(
            """
            INSERT OR IGNORE INTO "MenuEntries" ("Key", "Title", "Icon", "DefaultExpanded") VALUES
                ('periodic', 'Changement filtre périodique', '🟦', 1),
                ('fouling', 'Changement sur encrassement', '🟪', 1);
            """);

        if (!SchemaInspector.GetColumns(ctx, "FilterVarieties").Contains("Icon"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "FilterVarieties" ADD COLUMN "Icon" TEXT NOT NULL DEFAULT '▫';""");
    }

    /// <summary>Courroies : un type (référence) par fonction. L'ancien type unique ("BeltType", colonne conservée
    /// mais plus lue) est repris pour chaque fonction qui a une quantité ; s'il contient « 1400 SPA / 1550 SPA »
    /// (fusion soufflage / extraction faite à la main), il est coupé : avant le " / " = soufflage, après =
    /// extraction. Idempotent.</summary>
    private static void AddBeltFunctionTypeColumns(FiltresDbContext ctx)
    {
        var belts = SchemaInspector.GetColumns(ctx, "Belts");
        if (belts.Contains("BeltTypeSoufflage")) return;

        ctx.Database.ExecuteSqlRaw("""ALTER TABLE "Belts" ADD COLUMN "BeltTypeSoufflage" TEXT NULL;""");
        ctx.Database.ExecuteSqlRaw("""ALTER TABLE "Belts" ADD COLUMN "BeltTypeExtraction" TEXT NULL;""");
        if (!belts.Contains("BeltType")) return;

        ctx.Database.ExecuteSqlRaw(
            """
            UPDATE "Belts" SET
                "BeltTypeSoufflage" = CASE
                    WHEN "QuantitySoufflage" > 0 AND "QuantityExtraction" > 0 AND instr("BeltType", ' / ') > 0 THEN trim(substr("BeltType", 1, instr("BeltType", ' / ') - 1))
                    WHEN "QuantitySoufflage" > 0 THEN "BeltType" END,
                "BeltTypeExtraction" = CASE
                    WHEN "QuantitySoufflage" > 0 AND "QuantityExtraction" > 0 AND instr("BeltType", ' / ') > 0 THEN trim(substr("BeltType", instr("BeltType", ' / ') + 3))
                    WHEN "QuantityExtraction" > 0 THEN "BeltType" END;
            """);
    }

    /// <summary>Courroies : chaque centrale a une quantité de courroies de soufflage et une d'extraction, et un
    /// remplacement précise quelles fonctions ont été changées (comme les roulements). L'ancienne quantité unique
    /// ("QuantityInPlace", colonne conservée mais plus lue) est reprise comme quantité de soufflage ; les
    /// remplacements existants gardent leur quantité sans fonction cochée. Idempotent.</summary>
    private static void AddBeltFunctionColumns(FiltresDbContext ctx)
    {
        var belts = SchemaInspector.GetColumns(ctx, "Belts");
        if (!belts.Contains("QuantitySoufflage"))
        {
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "Belts" ADD COLUMN "QuantitySoufflage" INTEGER NOT NULL DEFAULT 0;""");
            if (belts.Contains("QuantityInPlace"))
                ctx.Database.ExecuteSqlRaw("""UPDATE "Belts" SET "QuantitySoufflage" = "QuantityInPlace";""");
        }
        if (!belts.Contains("QuantityExtraction"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "Belts" ADD COLUMN "QuantityExtraction" INTEGER NOT NULL DEFAULT 0;""");

        var replacements = SchemaInspector.GetColumns(ctx, "BeltReplacements");
        if (!replacements.Contains("ChangedSoufflage"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "BeltReplacements" ADD COLUMN "ChangedSoufflage" INTEGER NOT NULL DEFAULT 0;""");
        if (!replacements.Contains("ChangedExtraction"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "BeltReplacements" ADD COLUMN "ChangedExtraction" INTEGER NOT NULL DEFAULT 0;""");
    }

    /// <summary>Le contenu des colonnes "Type" (filtres G4 / G3 / Charbon et F7 à H14), "Type de courroies"
    /// et "Réf. roulement" (avant / arrière / volute) est désormais toujours en majuscules (saisie convertie,
    /// voir EditField côté WPF) : les valeurs existantes sont converties ici. <c>UPPER()</c> de SQLite ne
    /// convertit que l'ASCII (un « é » resterait en minuscule) : conversion .NET via une fonction SQL
    /// enregistrée sur la connexion, ouverte pendant toute la migration (transaction).</summary>
    private static void UppercaseTypeAndReferenceColumns(FiltresDbContext ctx)
    {
        var connection = (SqliteConnection)ctx.Database.GetDbConnection();
        connection.CreateFunction("dotnet_upper", (string? value) => value?.ToUpperInvariant(), isDeterministic: true);

        ctx.Database.ExecuteSqlRaw("""UPDATE "PeriodicFilters" SET "MediaType" = dotnet_upper("MediaType");""");
        ctx.Database.ExecuteSqlRaw("""UPDATE "DynamicFilters" SET "FilterType" = dotnet_upper("FilterType") WHERE "FilterType" IS NOT NULL;""");
        ctx.Database.ExecuteSqlRaw("""UPDATE "Belts" SET "BeltType" = dotnet_upper("BeltType") WHERE "BeltType" IS NOT NULL;""");
        ctx.Database.ExecuteSqlRaw(
            """
            UPDATE "BearingUnits" SET
                "RefAvant" = dotnet_upper("RefAvant"),
                "RefArriere" = dotnet_upper("RefArriere"),
                "RefVolute" = dotnet_upper("RefVolute");
            """);
    }

    /// <summary>Modules "Courroies" et "Roulements" (menu Paramètres, activables indépendamment) : même
    /// principe que <see cref="DynamicFilter"/> (menu "Filtres F7 à H14" - familles créées à la main,
    /// historique de remplacements ponctuels sans périodicité mensuelle fixe), mais chacun est un module
    /// unique (pas de variétés multiples créées par l'utilisateur), donc sans la table "FilterVarieties"
    /// intermédiaire. "Roulements" a trois positions (avant/arrière/volute) : chaque enregistrement de
    /// remplacement précise lesquelles ont été changées ce jour-là (voir <see cref="BearingReplacement"/>).</summary>
    private static void AddBeltAndBearingSchema(FiltresDbContext ctx)
    {
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "BeltFamilies" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_BeltFamilies" PRIMARY KEY AUTOINCREMENT,
                "Nom" TEXT NOT NULL
            );
            """);

        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "Belts" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Belts" PRIMARY KEY AUTOINCREMENT,
                "Location" TEXT NOT NULL DEFAULT '',
                "BeltType" TEXT NULL,
                "QuantityInPlace" INTEGER NOT NULL DEFAULT 0,
                "Commentaire" TEXT NULL,
                "RowColorId" INTEGER NULL,
                "BeltFamilyId" INTEGER NULL,
                CONSTRAINT "FK_Belts_BeltFamilies_BeltFamilyId" FOREIGN KEY ("BeltFamilyId") REFERENCES "BeltFamilies" ("Id") ON DELETE SET NULL
            );
            """);
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_Belts_BeltFamilyId" ON "Belts" ("BeltFamilyId");""");

        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "BeltReplacements" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_BeltReplacements" PRIMARY KEY AUTOINCREMENT,
                "BeltId" INTEGER NOT NULL,
                "QuantityChanged" INTEGER NOT NULL DEFAULT 0,
                "DateChanged" TEXT NULL,
                CONSTRAINT "FK_BeltReplacements_Belts_BeltId" FOREIGN KEY ("BeltId") REFERENCES "Belts" ("Id") ON DELETE CASCADE
            );
            """);
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_BeltReplacements_BeltId" ON "BeltReplacements" ("BeltId");""");

        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "BearingFamilies" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_BearingFamilies" PRIMARY KEY AUTOINCREMENT,
                "Nom" TEXT NOT NULL
            );
            """);

        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "BearingUnits" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_BearingUnits" PRIMARY KEY AUTOINCREMENT,
                "Location" TEXT NOT NULL DEFAULT '',
                "CentraleType" TEXT NOT NULL DEFAULT 'Courroies',
                "RefAvant" TEXT NULL,
                "RefArriere" TEXT NULL,
                "RefVolute" TEXT NULL,
                "Commentaire" TEXT NULL,
                "RowColorId" INTEGER NULL,
                "BearingFamilyId" INTEGER NULL,
                CONSTRAINT "FK_BearingUnits_BearingFamilies_BearingFamilyId" FOREIGN KEY ("BearingFamilyId") REFERENCES "BearingFamilies" ("Id") ON DELETE SET NULL
            );
            """);
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_BearingUnits_BearingFamilyId" ON "BearingUnits" ("BearingFamilyId");""");

        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "BearingReplacements" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_BearingReplacements" PRIMARY KEY AUTOINCREMENT,
                "BearingUnitId" INTEGER NOT NULL,
                "DateChanged" TEXT NULL,
                "ChangedAvant" INTEGER NOT NULL DEFAULT 0,
                "ChangedArriere" INTEGER NOT NULL DEFAULT 0,
                "ChangedVolute" INTEGER NOT NULL DEFAULT 0,
                CONSTRAINT "FK_BearingReplacements_BearingUnits_BearingUnitId" FOREIGN KEY ("BearingUnitId") REFERENCES "BearingUnits" ("Id") ON DELETE CASCADE
            );
            """);
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_BearingReplacements_BearingUnitId" ON "BearingReplacements" ("BearingUnitId");""");
    }

    /// <summary>Le champ "Référence Liste K7" (écran Filtres G3) est retiré à la demande de l'utilisateur :
    /// édition, export Excel et modèle.</summary>
    private static void RemoveK7ReferenceColumn(FiltresDbContext ctx)
    {
        if (SchemaInspector.GetColumns(ctx, "PeriodicFilters").Contains("K7Reference"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "PeriodicFilters" DROP COLUMN "K7Reference";""");
    }

    /// <summary>Le champ "Notes" des filtres (PeriodicFilter/DynamicFilter) n'était accessible que depuis
    /// la fenêtre Ajouter/Modifier - jamais affiché en grille ni à l'impression - retiré à la demande de
    /// l'utilisateur. Sans rapport avec OrderLine.Notes ("Référence fournisseur", Commande/Inventaire),
    /// activement affiché, qui n'est pas touché.</summary>
    private static void RemoveFilterNotesColumns(FiltresDbContext ctx)
    {
        if (SchemaInspector.GetColumns(ctx, "PeriodicFilters").Contains("Notes"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "PeriodicFilters" DROP COLUMN "Notes";""");
        if (SchemaInspector.GetColumns(ctx, "DynamicFilters").Contains("Notes"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "DynamicFilters" DROP COLUMN "Notes";""");
    }

    /// <summary>Colorisation de ligne (clic droit) : palette de couleurs nommées réglée dans Paramètres
    /// (table "RowColors", partagée en base comme les familles K7), et colonne "RowColorId" sur chaque
    /// table dont les lignes peuvent être colorées.</summary>
    private static void AddRowColorSchema(FiltresDbContext ctx)
    {
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "RowColors" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_RowColors" PRIMARY KEY AUTOINCREMENT,
                "Nom" TEXT NOT NULL,
                "Hex" TEXT NOT NULL DEFAULT '#FFFFFF',
                "Ordre" INTEGER NOT NULL DEFAULT 0
            );
            """);

        foreach (var table in new[] { "PeriodicFilters", "DynamicFilters", "K7Locations", "OrderLines" })
        {
            // Un nom de table ne peut pas être passé en paramètre SQL ; "table" vient uniquement de la
            // liste en dur ci-dessus (jamais d'une saisie), donc aucun risque d'injection.
#pragma warning disable EF1002
            if (!SchemaInspector.GetColumns(ctx, table).Contains("RowColorId"))
                ctx.Database.ExecuteSqlRaw($"""ALTER TABLE "{table}" ADD COLUMN "RowColorId" INTEGER NULL;""");
#pragma warning restore EF1002
        }
    }

    /// <summary>Colonne "Commentaire" affichée en dernière position sur tous les écrans de filtres (G4
    /// plissés, G4 plan, G3, Charbon, et chaque variété "Filtres F7 à H14") - pas sur Commande ni
    /// Inventaire.</summary>
    private static void AddFilterCommentaireColumns(FiltresDbContext ctx)
    {
        if (!SchemaInspector.GetColumns(ctx, "PeriodicFilters").Contains("Commentaire"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "PeriodicFilters" ADD COLUMN "Commentaire" TEXT NULL;""");
        if (!SchemaInspector.GetColumns(ctx, "DynamicFilters").Contains("Commentaire"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "DynamicFilters" ADD COLUMN "Commentaire" TEXT NULL;""");
    }

    /// <summary>Suppression définitive de la fonctionnalité "Filtres F7 à H13" (demandée explicitement par
    /// l'utilisateur), données ET structure : table des filtres, de leurs remplacements, de leurs familles,
    /// et de leur rattachement à Commande / Inventaire. Les lignes de Commande / Inventaire dont la famille
    /// était un Type F7 à H13 (FamilyOverrideType) repassent en famille automatique.</summary>
    private static void RemoveOpacimetricFeature(FiltresDbContext ctx)
    {
        if (SchemaInspector.GetColumns(ctx, "OrderLines").Contains("FamilyOverrideType"))
        {
            ctx.Database.ExecuteSqlRaw("""UPDATE "OrderLines" SET "FamilyOverride" = NULL WHERE "FamilyOverrideType" IS NOT NULL;""");
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "OrderLines" DROP COLUMN "FamilyOverrideType";""");
        }
        ctx.Database.ExecuteSqlRaw("""DROP TABLE IF EXISTS "OrderLineOpacimetricFilters";""");
        ctx.Database.ExecuteSqlRaw("""DROP TABLE IF EXISTS "OpacimetricReplacements";""");
        ctx.Database.ExecuteSqlRaw("""DROP TABLE IF EXISTS "OpacimetricFilters";""");
        ctx.Database.ExecuteSqlRaw("""DROP TABLE IF EXISTS "OpacimetricFamilies";""");
    }

    /// <summary>Menu dépliant "Filtres F7 à H14" (barre latérale) : variétés de filtres créées librement
    /// par l'utilisateur (<see cref="FilterVariety"/>), chacune avec ses propres filtres
    /// (<see cref="DynamicFilter"/>), familles (<see cref="DynamicFilterFamily"/>) et rattachement à
    /// Commande / Inventaire (<see cref="OrderLineDynamicFilter"/>). Généralisation de l'ancienne
    /// fonctionnalité "Filtres F7 à H13" (une seule variété codée en dur, supprimée en v17) à un nombre
    /// quelconque de variétés créées à la main. Réutilise le champ "FamilyOverrideType" (colonne texte
    /// libre) pour le choix manuel de famille par Type, comme l'ancienne fonctionnalité : cette colonne
    /// avait été supprimée en v17, elle est recréée ici avec le même rôle.</summary>
    private static void AddDynamicFilterSchema(FiltresDbContext ctx)
    {
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "FilterVarieties" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_FilterVarieties" PRIMARY KEY AUTOINCREMENT,
                "Nom" TEXT NOT NULL,
                "Ordre" INTEGER NOT NULL DEFAULT 0
            );
            """);

        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "DynamicFilterFamilies" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_DynamicFilterFamilies" PRIMARY KEY AUTOINCREMENT,
                "VarietyId" INTEGER NOT NULL,
                "Nom" TEXT NOT NULL,
                CONSTRAINT "FK_DynamicFilterFamilies_FilterVarieties_VarietyId" FOREIGN KEY ("VarietyId") REFERENCES "FilterVarieties" ("Id") ON DELETE CASCADE
            );
            """);
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_DynamicFilterFamilies_VarietyId" ON "DynamicFilterFamilies" ("VarietyId");""");

        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "DynamicFilters" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_DynamicFilters" PRIMARY KEY AUTOINCREMENT,
                "VarietyId" INTEGER NOT NULL,
                "Location" TEXT NOT NULL DEFAULT '',
                "Dimension" TEXT NOT NULL DEFAULT '',
                "FilterType" TEXT NULL,
                "QuantityInPlace" INTEGER NOT NULL DEFAULT 0,
                "Notes" TEXT NULL,
                "DynamicFilterFamilyId" INTEGER NULL,
                CONSTRAINT "FK_DynamicFilters_FilterVarieties_VarietyId" FOREIGN KEY ("VarietyId") REFERENCES "FilterVarieties" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_DynamicFilters_DynamicFilterFamilies_DynamicFilterFamilyId" FOREIGN KEY ("DynamicFilterFamilyId") REFERENCES "DynamicFilterFamilies" ("Id") ON DELETE SET NULL
            );
            """);
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_DynamicFilters_VarietyId" ON "DynamicFilters" ("VarietyId");""");
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_DynamicFilters_DynamicFilterFamilyId" ON "DynamicFilters" ("DynamicFilterFamilyId");""");

        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "DynamicFilterReplacements" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_DynamicFilterReplacements" PRIMARY KEY AUTOINCREMENT,
                "DynamicFilterId" INTEGER NOT NULL,
                "QuantityChanged" INTEGER NOT NULL DEFAULT 0,
                "DateChanged" TEXT NULL,
                CONSTRAINT "FK_DynamicFilterReplacements_DynamicFilters_DynamicFilterId" FOREIGN KEY ("DynamicFilterId") REFERENCES "DynamicFilters" ("Id") ON DELETE CASCADE
            );
            """);
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_DynamicFilterReplacements_DynamicFilterId" ON "DynamicFilterReplacements" ("DynamicFilterId");""");

        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "OrderLineDynamicFilters" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_OrderLineDynamicFilters" PRIMARY KEY AUTOINCREMENT,
                "OrderLineId" INTEGER NOT NULL,
                "DynamicFilterId" INTEGER NOT NULL,
                CONSTRAINT "FK_OrderLineDynamicFilters_OrderLines_OrderLineId" FOREIGN KEY ("OrderLineId") REFERENCES "OrderLines" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_OrderLineDynamicFilters_DynamicFilters_DynamicFilterId" FOREIGN KEY ("DynamicFilterId") REFERENCES "DynamicFilters" ("Id") ON DELETE CASCADE
            );
            """);
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_OrderLineDynamicFilters_OrderLineId" ON "OrderLineDynamicFilters" ("OrderLineId");""");
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_OrderLineDynamicFilters_DynamicFilterId" ON "OrderLineDynamicFilters" ("DynamicFilterId");""");

        if (!SchemaInspector.GetColumns(ctx, "OrderLines").Contains("FamilyOverrideType"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "OrderLines" ADD COLUMN "FamilyOverrideType" TEXT NULL;""");
    }

    /// <summary>La famille "Filtres F7 à H13" (FamilyOverride = 100) n'existe plus : les lignes qui l'avaient
    /// repassent en automatique ; 100 désigne désormais un Type F7 à H13 choisi (FamilyOverrideType).</summary>
    private static void AddOrderLineFamilyOverrideTypeColumn(FiltresDbContext ctx)
    {
        if (!SchemaInspector.GetColumns(ctx, "OrderLines").Contains("FamilyOverrideType"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "OrderLines" ADD COLUMN "FamilyOverrideType" TEXT NULL;""");
        ctx.Database.ExecuteSqlRaw("""UPDATE "OrderLines" SET "FamilyOverride" = NULL WHERE "FamilyOverride" = 100 AND "FamilyOverrideType" IS NULL;""");
    }

    private static void AddOrderLineOpacimetricFilters(FiltresDbContext ctx)
    {
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "OrderLineOpacimetricFilters" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_OrderLineOpacimetricFilters" PRIMARY KEY AUTOINCREMENT,
                "OrderLineId" INTEGER NOT NULL,
                "OpacimetricFilterId" INTEGER NOT NULL,
                CONSTRAINT "FK_OrderLineOpacimetricFilters_OrderLines_OrderLineId" FOREIGN KEY ("OrderLineId") REFERENCES "OrderLines" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_OrderLineOpacimetricFilters_OpacimetricFilters_OpacimetricFilterId" FOREIGN KEY ("OpacimetricFilterId") REFERENCES "OpacimetricFilters" ("Id") ON DELETE CASCADE
            );
            """);
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_OrderLineOpacimetricFilters_OrderLineId" ON "OrderLineOpacimetricFilters" ("OrderLineId");""");
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_OrderLineOpacimetricFilters_OpacimetricFilterId" ON "OrderLineOpacimetricFilters" ("OpacimetricFilterId");""");
    }

    private static void AddOpacimetricFamilies(FiltresDbContext ctx)
    {
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "OpacimetricFamilies" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_OpacimetricFamilies" PRIMARY KEY AUTOINCREMENT,
                "Nom" TEXT NOT NULL
            );
            """);
        if (!SchemaInspector.GetColumns(ctx, "OpacimetricFilters").Contains("OpacimetricFamilyId"))
            ctx.Database.ExecuteSqlRaw(
                """ALTER TABLE "OpacimetricFilters" ADD COLUMN "OpacimetricFamilyId" INTEGER NULL REFERENCES "OpacimetricFamilies" ("Id") ON DELETE SET NULL;""");
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_OpacimetricFilters_OpacimetricFamilyId" ON "OpacimetricFilters" ("OpacimetricFamilyId");""");
    }

    private static void AddSharedAssetsTable(FiltresDbContext ctx) =>
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "SharedAssets" (
                "Key" TEXT NOT NULL CONSTRAINT "PK_SharedAssets" PRIMARY KEY,
                "Data" BLOB NOT NULL
            );
            """);

    private static void AddOrderLineManualNeedColumn(FiltresDbContext ctx)
    {
        if (!SchemaInspector.GetColumns(ctx, "OrderLines").Contains("ManualNeed"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "OrderLines" ADD COLUMN "ManualNeed" INTEGER NULL;""");
    }

    private static void AddOrderLineFamilyOverrideColumn(FiltresDbContext ctx)
    {
        if (!SchemaInspector.GetColumns(ctx, "OrderLines").Contains("FamilyOverride"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "OrderLines" ADD COLUMN "FamilyOverride" INTEGER NULL;""");
    }

    private static void AddOpacimetricFilterTypeColumn(FiltresDbContext ctx)
    {
        if (!SchemaInspector.GetColumns(ctx, "OpacimetricFilters").Contains("FilterType"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "OpacimetricFilters" ADD COLUMN "FilterType" TEXT NULL;""");
    }

    /// <summary>Familles saisies manuellement, remplacées depuis par des familles déduites des filtres
    /// rattachés : la table et la colonne restent en base mais ne sont plus utilisées.</summary>
    private static void AddOrderFamilies(FiltresDbContext ctx)
    {
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "OrderFamilies" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_OrderFamilies" PRIMARY KEY AUTOINCREMENT,
                "Nom" TEXT NOT NULL
            );
            """);
        if (!SchemaInspector.GetColumns(ctx, "OrderLines").Contains("OrderFamilyId"))
            ctx.Database.ExecuteSqlRaw(
                """ALTER TABLE "OrderLines" ADD COLUMN "OrderFamilyId" INTEGER NULL REFERENCES "OrderFamilies" ("Id") ON DELETE SET NULL;""");
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_OrderLines_OrderFamilyId" ON "OrderLines" ("OrderFamilyId");""");
    }

    private static void AddOrderLineInventaireColumn(FiltresDbContext ctx)
    {
        if (!SchemaInspector.GetColumns(ctx, "OrderLines").Contains("Inventaire"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "OrderLines" ADD COLUMN "Inventaire" INTEGER NULL;""");
    }

    private static void DropOrderLineUniteColumn(FiltresDbContext ctx)
    {
        if (SchemaInspector.GetColumns(ctx, "OrderLines").Contains("Unite"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "OrderLines" DROP COLUMN "Unite";""");
    }

    /// <summary>Colonne "Destination" des écrans Commande et Inventaire, vide pour les lignes existantes.</summary>
    private static void EnsureOrderLineDestinationColumn(FiltresDbContext ctx)
    {
        var cols = SchemaInspector.GetColumns(ctx, "OrderLines");
        if (!cols.Contains("Destination"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "OrderLines" ADD COLUMN "Destination" TEXT NULL;""");
    }

    /// <summary>Option "Changé tous les 15 jours" (G4 plissé, voir README) : ajoute à "PeriodicFilters"
    /// la colonne booléenne correspondante, à 0 (false) par défaut pour toutes les lignes existantes,
    /// sans toucher aux données déjà en base.</summary>
    private static void EnsureChangedEvery15DaysColumn(FiltresDbContext ctx)
    {
        var cols = SchemaInspector.GetColumns(ctx, "PeriodicFilters");
        if (!cols.Contains("ChangedEvery15Days"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "PeriodicFilters" ADD COLUMN "ChangedEvery15Days" INTEGER NOT NULL DEFAULT 0;""");
    }

    /// <summary>Suppression définitive de "pour devis" et "filtres à refacturer" (voir README, section
    /// "Suppression définitive de « pour devis » et « filtres à refacturer »"), demandée explicitement
    /// par l'utilisateur le 25/09/2026 : données ET structure. Déjà exécutée une fois sur la base de
    /// production réelle via un script ponctuel ; ce nettoyage est reproduit ici (idempotent, ne fait
    /// rien si déjà appliqué) uniquement en filet de sécurité pour toute copie de la base antérieure à
    /// cette date (ex. une sauvegarde restaurée) qui contiendrait encore ces données/cette table.
    /// L'entité et le DbSet <c>RefacturingLine</c> n'existent plus dans le code : on ne peut donc plus
    /// utiliser EF Core pour cette table, uniquement du SQL brut.</summary>
    private static void RemovePourDevisAndRefacturingData(FiltresDbContext ctx)
    {
        var cols = SchemaInspector.GetColumns(ctx, "OrderLines");
        if (cols.Count > 0)
        {
            // OrderDocumentType.PourDevis valait 1 (CommandeChmy = 0) avant sa suppression de l'enum.
            ctx.Database.ExecuteSqlRaw("""DELETE FROM "OrderLinePeriodicFilters" WHERE "OrderLineId" IN (SELECT "Id" FROM "OrderLines" WHERE "DocumentType" = 1);""");
            ctx.Database.ExecuteSqlRaw("""DELETE FROM "OrderLines" WHERE "DocumentType" = 1;""");
        }
        ctx.Database.ExecuteSqlRaw("""DROP TABLE IF EXISTS "RefacturingLines";""");
    }

    /// <summary>Fusion Inventaire / Commande chmy (voir README) : ajoute à "OrderLines" les colonnes
    /// nécessaires à l'accueil des anciennes lignes "InventoryLine" ("Unite" et le marqueur technique
    /// "MigratedFromInventoryLineId"), sans toucher aux données existantes.</summary>
    private static void EnsureInventoryOrderMergeSchema(FiltresDbContext ctx)
    {
        var cols = SchemaInspector.GetColumns(ctx, "OrderLines");
        if (!cols.Contains("Unite"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "OrderLines" ADD COLUMN "Unite" TEXT NULL;""");
        if (!cols.Contains("MigratedFromInventoryLineId"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "OrderLines" ADD COLUMN "MigratedFromInventoryLineId" INTEGER NULL;""");
    }

    /// <summary>Migration de données (une fois, idempotente via "MigratedFromInventoryLineId") : copie
    /// chaque ligne "InventoryLine" pas encore migrée vers "OrderLines" (type CommandeChmy), pour que les
    /// écrans "Inventaire" et "Commande chmy" partagent désormais les mêmes lignes. La table
    /// "InventoryLines" d'origine n'est ni vidée ni modifiée : elle reste une copie de sauvegarde inerte.</summary>
    private static void MigrateInventoryLinesIntoOrderLines(FiltresDbContext ctx)
    {
        var alreadyMigrated = ctx.OrderLines
            .Where(o => o.MigratedFromInventoryLineId != null)
            .Select(o => o.MigratedFromInventoryLineId!.Value)
            .ToHashSet();

        var toMigrate = ctx.InventoryLines
            .Where(i => !alreadyMigrated.Contains(i.Id))
            .OrderBy(i => i.Ordre)
            .ToList();

        if (toMigrate.Count == 0) return;

        var nextOrdre = (ctx.OrderLines.Where(o => o.DocumentType == OrderDocumentType.CommandeChmy)
            .Select(o => (int?)o.Ordre).Max() ?? 0) + 1;

        // SQL brut et non ctx.OrderLines.Add : les colonnes ajoutées par les migrations suivantes
        // n'existent pas encore à ce stade.
        var documentType = (int)OrderDocumentType.CommandeChmy;
        foreach (var inv in toMigrate)
        {
            var ordre = nextOrdre++;
            ctx.Database.ExecuteSqlInterpolated($"""
                INSERT INTO "OrderLines" ("DocumentType", "Ordre", "Designation", "Dimension", "Quantite", "Unite", "Notes", "MigratedFromInventoryLineId")
                VALUES ({documentType}, {ordre}, {inv.Designation}, {inv.Dimension}, {inv.Quantite}, {inv.Unite}, {inv.Notes}, {inv.Id});
                """);
        }
    }

    /// <summary>Familles K7 (voir README) : crée la table "K7Families" et ajoute à "K7Locations" les
    /// colonnes de rattachement, sans toucher aux données existantes.</summary>
    private static void EnsureK7FamilySchema(FiltresDbContext ctx)
    {
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "K7Families" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_K7Families" PRIMARY KEY AUTOINCREMENT,
                "Nom" TEXT NOT NULL,
                "Periodicite" TEXT NOT NULL DEFAULT ''
            );
            """);

        var cols = SchemaInspector.GetColumns(ctx, "K7Locations");
        if (!cols.Contains("K7FamilyId"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "K7Locations" ADD COLUMN "K7FamilyId" INTEGER NULL;""");
        if (!cols.Contains("IsFamilyHeader"))
            ctx.Database.ExecuteSqlRaw("""ALTER TABLE "K7Locations" ADD COLUMN "IsFamilyHeader" INTEGER NOT NULL DEFAULT 0;""");

        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_K7Locations_K7FamilyId" ON "K7Locations" ("K7FamilyId");""");
    }

    private static void EnsureOrderLinePeriodicFilterTable(FiltresDbContext ctx)
    {
        ctx.Database.ExecuteSqlRaw(
            """
            CREATE TABLE IF NOT EXISTS "OrderLinePeriodicFilters" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_OrderLinePeriodicFilters" PRIMARY KEY AUTOINCREMENT,
                "OrderLineId" INTEGER NOT NULL,
                "PeriodicFilterId" INTEGER NOT NULL,
                CONSTRAINT "FK_OrderLinePeriodicFilters_OrderLines_OrderLineId" FOREIGN KEY ("OrderLineId") REFERENCES "OrderLines" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_OrderLinePeriodicFilters_PeriodicFilters_PeriodicFilterId" FOREIGN KEY ("PeriodicFilterId") REFERENCES "PeriodicFilters" ("Id") ON DELETE CASCADE
            );
            """);
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_OrderLinePeriodicFilters_OrderLineId" ON "OrderLinePeriodicFilters" ("OrderLineId");""");
        ctx.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_OrderLinePeriodicFilters_PeriodicFilterId" ON "OrderLinePeriodicFilters" ("PeriodicFilterId");""");
    }
}
