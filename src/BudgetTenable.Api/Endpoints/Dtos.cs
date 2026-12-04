using BudgetTenable.Core.Budget;
using BudgetTenable.Core.Domain;

namespace BudgetTenable.Api.Endpoints;

public sealed record CategoryDto(
    string Id, string Label, CategoryGroup Group, decimal Percentage, decimal Amount, bool Annual, string? Note, decimal CurrentAverage, int Order, int? AccountId,
    /// <summary>Existe à la période demandée.</summary>
    bool Active,
    /// <summary>Existe à la période en cours (sert aux listes de choix).</summary>
    bool ActiveNow,
    string? ActiveFrom,
    /// <summary>Période à partir de laquelle la catégorie est arrêtée, si elle l'est à la période demandée.</summary>
    string? EndedFrom,
    /// <summary>Nombre d'opérations classées dedans.</summary>
    int UsedBy)
{
    public static CategoryDto From(CategoryState st, bool activeNow, int usedBy)
    {
        var c = st.Category;
        return new(c.Id, c.Label, c.Group, c.Percentage, c.Amount, c.Annual, c.Note, c.CurrentAverage, c.Order, c.AccountId, st.Active, activeNow, c.ActiveFrom, st.EndedFrom, usedBy);
    }
}

public sealed record LaterChange(string Kind, string? CategoryId, string From);
public sealed record BudgetDto(BudgetSettings Settings, List<CategoryDto> Categories, DateOnly Today, string CurrentPeriod, string Period, List<LaterChange> LaterChanges);
public sealed record CategoryUpdate(string Id, string? Label, decimal? Percentage, decimal? Amount, int? AccountId = null);
/// <summary>Modification du budget à partir de <paramref name="Period"/> (la période en cours si absente).</summary>
public sealed record BudgetUpdate(BudgetSettings Settings, List<CategoryUpdate>? Categories, string? Period = null, bool? Propagate = null);
public sealed record ResetRequest(string? Period);

public sealed record AccountDto(int Id, string Label, AccountType Type, string Currency, int? DeferredCutoffDay = null, int? DeferredDebitDay = null);

public sealed record TransactionDto(
    int Id, int AccountId, string AccountLabel, DateOnly Date, decimal Amount, string? Counterparty, string? Remittance,
    string? Note, string? CategoryId, string Source, bool IsInternalTransfer, bool IsManual, string Status, string SuggestedPattern, bool IsCard = false)
{
    public static TransactionDto From(Transaction t) => new(
        t.Id, t.AccountId, t.Account?.Label ?? "", t.BookingDate, t.Amount, t.Counterparty, t.RemittanceInfo, t.Note, t.CategoryId,
        t.CategorySource.ToString().ToLowerInvariant(), t.IsInternalTransfer, t.IsManual, t.Status.ToString().ToLowerInvariant(),
        BudgetTenable.Core.Rules.RuleMatcher.SuggestPattern(t), t.IsCardPayment);
}

/// <summary>Montant signé comme en banque : négatif = dépense, positif = remboursement.</summary>
/// <param name="IsCard">Paiement par carte d'un compte à débit différé (vrai par défaut sur un tel compte).</param>
public sealed record TransactionInput(DateOnly? Date, decimal? Amount, string? CategoryId, string? Note, int? AccountId, bool? IsInternalTransfer, bool? IsCard = null);
public sealed record TransactionList(int Total, List<TransactionDto> Items);

public sealed record RuleDto(
    int Id, string Pattern, bool IsRegex, RuleField Field, string? CategoryId, bool MarksInternalTransfer,
    int Priority, RuleDirection Direction, decimal? MinAmount, decimal? MaxAmount, bool Enabled)
{
    public static RuleDto From(Rule r) => new(r.Id, r.Pattern, r.IsRegex, r.Field, r.CategoryId, r.MarksInternalTransfer, r.Priority, r.Direction, r.MinAmount, r.MaxAmount, r.Enabled);
}

public sealed record RuleInput(
    string? Pattern, bool? IsRegex, RuleField? Field, string? CategoryId, bool? MarksInternalTransfer,
    int? Priority, RuleDirection? Direction, decimal? MinAmount, decimal? MaxAmount, bool? Enabled);

public sealed record RuleCreated(RuleDto Rule, int Applied);
public sealed record ApplyRulesRequest(bool? All);
public sealed record ImportResult(string Format, int Parsed, int Added, int Duplicates, int Categorized, int ToSort, int Reconciled = 0);
public sealed record LoginRequest(string? Pin);

// ----- Collage d'opérations depuis le site de la banque -----
public sealed record PastePreviewRequest(string? Text, int? AccountId);

public sealed record ExistingRef(int Id, DateOnly Date, string Label, string? CategoryId, bool IsManual, bool IsPending);

public sealed record PasteItem(
    int Index, DateOnly Date, string? Time, decimal Amount, string Label, string? Detail, string? BankCategory, string? PaymentMethod,
    bool Pending, string ProviderId,
    /// <summary>new, duplicate ou reconcile.</summary>
    string Kind, bool Ambiguous, ExistingRef? Existing,
    string? SuggestedCategoryId,
    /// <summary>rule, existing, mapping, fixed (même montant qu'une charge fixe à payer) ou none.</summary>
    string SuggestionSource, bool Internal,
    /// <summary>Catégorie bancaire normalisée : relie l'opération à sa ligne dans <see cref="BankCategoryInfo"/>.</summary>
    string? BankKey);

public sealed record BankCategoryInfo(string Key, string Label, int Count, bool Known, bool Ignored, string? MappedCategoryId, string? MatchingCategoryId);
public sealed record PastePreview(int AccountId, List<PasteItem> Items, List<BankCategoryInfo> BankCategories, int Ignored);

public sealed record CommitItem(
    DateOnly Date, string? Label, string? Detail, string? BankCategory, string? PaymentMethod, bool Pending, decimal Amount, string? ProviderId,
    /// <summary>add, reconcile ou skip.</summary>
    string? Action, int? ReconcileId, string? CategoryId, string? NewCategoryKey, bool Internal);
public sealed record NewCategory(string Key, string Label, CategoryGroup Group, decimal? Amount = null, decimal? Percentage = null, int? AccountId = null);
public sealed record CommitMapping(string BankCategory, string? CategoryId, string? NewCategoryKey, bool Ignore);
public sealed record PasteCommitRequest(int AccountId, List<CommitItem>? Items, List<NewCategory>? NewCategories, List<CommitMapping>? Mappings);
public sealed record PasteCommitResult(int Added, int Reconciled, int Skipped, int CategoriesCreated, int MappingsSaved, int ToSort);

public sealed record CategoryCreate(
    string? Label, CategoryGroup? Group, bool? Annual = null, decimal? Percentage = null, decimal? Amount = null,
    int? AccountId = null, string? Note = null, string? From = null, decimal? Opening = null);
public sealed record CategoryEdit(string? Label, string? Note);
public sealed record ArchiveInput(string? From);
public sealed record MergeInput(string? IntoId);
public sealed record BankCategoryDto(string Key, string Label, string? CategoryId);

public sealed record FixedPaidInput(decimal? Amount, int? AccountId, DateOnly? Date);

public sealed record ExtraInput(decimal? Amount, string? Label, int? AccountId, DateOnly? Date);

/// <summary>Budget exceptionnel d'une période : <paramref name="Amount"/> est le montant prévu.</summary>
public sealed record OneOffInput(string? Label, decimal? Amount, string? Note);
public sealed record OneOffEdit(string? Label, decimal? Amount);
