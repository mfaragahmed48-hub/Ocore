using System;
using System.Collections.Generic;

namespace Ocore.desktop.Models
{
    /// <summary>
    /// Represents one returned line linked to its original purchase invoice item,
    /// batch and inventory cost layer.
    /// </summary>
    public class PurchaseReturnItem
    {
        public int Id { get; set; }

        public int ReturnId { get; set; }

        public int PurchaseInvoiceItemId { get; set; }

        public int ProductId { get; set; }

        public int BatchId { get; set; }

        public int CostLayerId { get; set; }

        public string ItemName { get; set; } = string.Empty;

        public string BatchNumber { get; set; } = string.Empty;

        public DateTime? ExpiryDate { get; set; }

        // Original quantities from the purchase invoice, converted to package units.
        public double OriginalPaidPackageQuantity { get; set; }

        public double OriginalFreePackageQuantity { get; set; }

        // Quantities already returned in previous purchase returns.
        public double PreviouslyReturnedPaidPackageQuantity { get; set; }

        public double PreviouslyReturnedFreePackageQuantity { get; set; }

        // Remaining quantities that may still be returned from the original invoice.
        public double RemainingPaidPackageQuantity { get; set; }

        public double RemainingFreePackageQuantity { get; set; }

        // Current quantity still available in the original inventory cost layer.
        // This can be lower than the invoice remainder after sales or consumption.
        public double AvailableCostLayerQuantity { get; set; }

        // Quantities selected for this return, stored internally as packages.
        public double PaidPackageQuantity { get; set; }

        public double FreePackageQuantity { get; set; }

        public double PackageQuantity => PaidPackageQuantity + FreePackageQuantity;

        // Original inventory cost assigned to each package in the source cost layer.
        public double UnitCost { get; set; }

        // Refund is calculated only for the paid returned quantity.
        public double RefundAmount { get; set; }

        // Unit information used by the return screen.
        public string PurchaseUnitName { get; set; } = string.Empty;

        public string PackageUnitName { get; set; } = string.Empty;

        public string SmallUnitName { get; set; } = string.Empty;

        public double UnitsPerPackage { get; set; } = 1;

        public List<string> AvailableUnits { get; set; }

        public string ReturnUnitName { get; set; } = string.Empty;

        public double ReturnUnitQuantity { get; set; }

        public double ReturnUnitPrice { get; set; }

        public PurchaseReturnItem()
        {
            AvailableUnits = new List<string>();
        }
    }
}