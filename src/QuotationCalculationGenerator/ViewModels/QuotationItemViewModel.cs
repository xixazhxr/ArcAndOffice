using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using QuotationCalculationGenerator.Models;
using QuotationCalculationGenerator.Services;

namespace QuotationCalculationGenerator.ViewModels;

/// <summary>Editable line item row. Notifies its owner whenever a value that affects the document changes.</summary>
public partial class QuotationItemViewModel : ObservableObject
{
    private static readonly HashSet<string> TrackedProperties = new()
    {
        nameof(ItemName), nameof(Description), nameof(Quantity), nameof(Unit),
        nameof(UnitPrice), nameof(DiscountType), nameof(DiscountValue), nameof(TaxRate)
    };

    private readonly ICalculationService _calc;
    private readonly Action<QuotationItemViewModel> _onChanged;
    private bool _suppressNotify;

    public QuotationItemViewModel(ICalculationService calc, Action<QuotationItemViewModel> onChanged)
    {
        _calc = calc;
        _onChanged = onChanged;
    }

    [ObservableProperty] private int _lineNumber;
    [ObservableProperty] private int? _catalogItemId;
    [ObservableProperty] private string _itemName = string.Empty;
    [ObservableProperty] private string? _description;
    [ObservableProperty] private string _unit = "pcs";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(LineTotal), nameof(GrossAmount))]
    private decimal _quantity = 1;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(LineTotal), nameof(GrossAmount))]
    private decimal _unitPrice;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(LineTotal))]
    private DiscountType _discountType = DiscountType.Percentage;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(LineTotal))]
    private decimal _discountValue;

    /// <summary>Tax rate (%) for this line.</summary>
    [ObservableProperty] private decimal _taxRate;

    public decimal GrossAmount => Math.Round(Quantity * UnitPrice, 2, MidpointRounding.AwayFromZero);

    public decimal LineTotal => _calc.CalculateLineTotal(Quantity, UnitPrice, DiscountType, DiscountValue);

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_suppressNotify && e.PropertyName is not null && TrackedProperties.Contains(e.PropertyName))
            _onChanged(this);
    }

    public static QuotationItemViewModel FromEntity(QuotationItem item, ICalculationService calc, Action<QuotationItemViewModel> onChanged)
    {
        var vm = new QuotationItemViewModel(calc, onChanged) { _suppressNotify = true };
        vm.CatalogItemId = item.CatalogItemId;
        vm.ItemName = item.ItemName;
        vm.Description = item.Description;
        vm.Quantity = item.Quantity;
        vm.Unit = item.Unit;
        vm.UnitPrice = item.UnitPrice;
        vm.DiscountType = item.DiscountType;
        vm.DiscountValue = item.DiscountValue;
        vm.TaxRate = item.TaxRate;
        vm._suppressNotify = false;
        return vm;
    }

    public static QuotationItemViewModel FromCatalog(CatalogItem item, ICalculationService calc, Action<QuotationItemViewModel> onChanged)
        => FromEntity(new QuotationItem
        {
            CatalogItemId = item.Id,
            ItemName = item.Name,
            Description = item.Description,
            Unit = item.Unit,
            UnitPrice = item.UnitPrice,
            TaxRate = item.TaxRate,
            Quantity = 1
        }, calc, onChanged);

    public QuotationItemViewModel Duplicate() => FromEntity(ToEntity(0), _calc, _onChanged);

    public QuotationItem ToEntity(int sortOrder) => new()
    {
        SortOrder = sortOrder,
        CatalogItemId = CatalogItemId,
        ItemName = (ItemName ?? string.Empty).Trim(),
        Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
        Quantity = Quantity,
        Unit = Unit?.Trim() ?? string.Empty,
        UnitPrice = UnitPrice,
        DiscountType = DiscountType,
        DiscountValue = DiscountValue,
        TaxRate = TaxRate,
        LineTotal = LineTotal
    };
}
