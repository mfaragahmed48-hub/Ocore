using System;
using System.Data.SQLite;

namespace Ocore.desktop.Services
{
    /// <summary>
    /// Handles inventory cost layers and historical sale/return cost allocations.
    /// All methods participate in the caller's SQLite transaction.
    /// </summary>
    internal static class InventoryCostLayerService
    {
        public static bool IsUntrackedProduct(
            SQLiteConnection connection,
            SQLiteTransaction transaction,
            int productId)
        {
            using (var command = new SQLiteCommand(@"
SELECT TrackBatchNumber, TrackExpiryDate
FROM InventoryProductTracking
WHERE ProductId = @ProductId;",
                connection,
                transaction))
            {
                command.Parameters.AddWithValue("@ProductId", productId);

                using (var reader = command.ExecuteReader())
                {
                    // لا نسمح بتحديد نوع التتبع عند غياب إعداداته.
                    if (!reader.Read())
                        throw new InvalidOperationException(
                            "إعدادات تتبع الصنف غير موجودة؛ لا يمكن تنفيذ البيع أو المرتجع.");

                    return Convert.ToInt32(reader["TrackBatchNumber"]) == 0 &&
                           Convert.ToInt32(reader["TrackExpiryDate"]) == 0;
                }
            }
        }

        public static int GetOrCreateUntrackedBatch(
            SQLiteConnection connection,
            SQLiteTransaction transaction,
            int productId,
            int supplierId,
            double unitCost,
            double receivedQuantity,
            int? activeAuditSessionId)
        {
            int batchId;
            bool existingBatch = false;
            double salePrice;

            using (var productCommand = new SQLiteCommand(
                "SELECT SalePrice FROM Products WHERE Id = @ProductId;", connection, transaction))
            {
                productCommand.Parameters.AddWithValue("@ProductId", productId);
                object value = productCommand.ExecuteScalar();
                if (value == null || value == DBNull.Value)
                    throw new InvalidOperationException("تعذر قراءة سعر بيع الصنف قبل إنشاء التشغيلة.");
                salePrice = Convert.ToDouble(value);
                if (double.IsNaN(salePrice) || double.IsInfinity(salePrice) || salePrice < 0)
                    throw new InvalidOperationException("سعر بيع الصنف غير صالح لإنشاء التشغيلة.");
            }

            using (var command = new SQLiteCommand(@"
SELECT Id
FROM Batches
WHERE ProductId = @ProductId
  AND TRIM(COALESCE(BatchNumber, '')) = ''
  AND TRIM(COALESCE(ExpiryDate, '')) = ''
  AND SalePrice IS NOT NULL
  AND ABS(SalePrice - @SalePrice) < 0.000001
ORDER BY Id
LIMIT 1;",
                connection,
                transaction))
            {
                command.Parameters.AddWithValue("@ProductId", productId);
                command.Parameters.AddWithValue("@SalePrice", salePrice);
                object existing = command.ExecuteScalar();

                if (existing != null && existing != DBNull.Value)
                {
                    batchId = Convert.ToInt32(existing);
                    existingBatch = true;
                }
                else
                {
                    using (var insert = new SQLiteCommand(@"
INSERT INTO Batches
(
    ProductId,
    SupplierId,
    BatchNumber,
    ExpiryDate,
    PurchasePrice,
    SalePrice,
    Quantity
)
VALUES
(
    @ProductId,
    @SupplierId,
    NULL,
    '',
    @UnitCost,
    @SalePrice,
    0
);
SELECT last_insert_rowid();",
                        connection,
                        transaction))
                    {
                        insert.Parameters.AddWithValue("@ProductId", productId);
                        insert.Parameters.AddWithValue("@SupplierId", supplierId);
                        insert.Parameters.AddWithValue("@UnitCost", unitCost);
                        insert.Parameters.AddWithValue("@SalePrice", salePrice);
                        batchId = Convert.ToInt32(insert.ExecuteScalar());
                    }
                }
            }

            if (existingBatch)
            {
                EnsureLegacyLayerCoverage(
                    connection, transaction, productId, batchId,
                    activeAuditSessionId);
            }

            using (var update = new SQLiteCommand(@"
UPDATE Batches
SET
    PurchasePrice =
        CASE
            -- أثناء الجرد لا تدخل الكمية المؤجلة في المتوسط قبل اعتمادها.
            WHEN @DeferQuantity = 1
            THEN COALESCE(PurchasePrice, 0)
            WHEN
                COALESCE((
                    SELECT SUM(RemainingQuantity)
                    FROM InventoryCostLayers
                    WHERE ProductId = @ProductId
                      AND BatchId = @BatchId
                      AND RemainingQuantity > 0
                ), 0) + @ReceivedQuantity > 0
            THEN
                (
                    COALESCE((
                        SELECT SUM(RemainingQuantity * UnitCost)
                        FROM InventoryCostLayers
                        WHERE ProductId = @ProductId
                          AND BatchId = @BatchId
                          AND RemainingQuantity > 0
                    ), 0)
                    + @UnitCost * @ReceivedQuantity
                )
                /
                (
                    COALESCE((
                        SELECT SUM(RemainingQuantity)
                        FROM InventoryCostLayers
                        WHERE ProductId = @ProductId
                          AND BatchId = @BatchId
                          AND RemainingQuantity > 0
                    ), 0) + @ReceivedQuantity
                )
            ELSE @UnitCost
        END,
    Quantity = CASE
        WHEN @DeferQuantity = 1 THEN COALESCE(Quantity, 0)
        ELSE COALESCE(Quantity, 0) + @ReceivedQuantity
    END
WHERE Id = @BatchId
  AND ProductId = @ProductId;",
                connection,
                transaction))
            {
                update.Parameters.AddWithValue("@UnitCost", unitCost);
                update.Parameters.AddWithValue(
                    "@DeferQuantity",
                    activeAuditSessionId.HasValue ? 1 : 0);
                update.Parameters.AddWithValue("@ReceivedQuantity", receivedQuantity);
                update.Parameters.AddWithValue("@BatchId", batchId);
                update.Parameters.AddWithValue("@ProductId", productId);

                if (update.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException(
                        "تعذر تحديث رصيد التشغيلة الموحدة للصنف.");
            }

            return batchId;
        }


        public static void EnsureLegacyLayerCoverage(
            SQLiteConnection connection,
            SQLiteTransaction transaction,
            int productId,
            int batchId,
            int? activeAuditSessionId)
        {
            if (productId <= 0 || batchId <= 0)
                throw new ArgumentException("بيانات الصنف أو التشغيلة غير صحيحة.");

            double batchQuantity;
            using (var command = new SQLiteCommand(@"
SELECT COALESCE(Quantity,0)
FROM Batches
WHERE Id=@BatchId AND ProductId=@ProductId;",
                connection, transaction))
            {
                command.Parameters.AddWithValue("@BatchId", batchId);
                command.Parameters.AddWithValue("@ProductId", productId);
                object value = command.ExecuteScalar();
                if (value == null || value == DBNull.Value)
                    throw new InvalidOperationException(
                        "التشغيلة غير موجودة للتحقق من طبقات التكلفة.");
                batchQuantity = Convert.ToDouble(value);
            }

            double pendingSales = 0;
            if (activeAuditSessionId.HasValue)
            {
                using (var command = new SQLiteCommand(@"
SELECT COALESCE(SUM(Quantity),0)
FROM InventoryCountPendingMovements
WHERE SessionId=@SessionId
  AND BatchId=@BatchId
  AND MovementType='Sale'
  AND ProcessingStatus IN ('Pending','Failed');",
                    connection, transaction))
                {
                    command.Parameters.AddWithValue("@SessionId", activeAuditSessionId.Value);
                    command.Parameters.AddWithValue("@BatchId", batchId);
                    pendingSales = Convert.ToDouble(command.ExecuteScalar());
                }
            }

            double existingLayerQuantity;
            using (var command = new SQLiteCommand(@"
SELECT COALESCE(SUM(RemainingQuantity),0)
FROM InventoryCostLayers
WHERE ProductId=@ProductId AND BatchId=@BatchId
  AND RemainingQuantity>0;",
                connection, transaction))
            {
                command.Parameters.AddWithValue("@ProductId", productId);
                command.Parameters.AddWithValue("@BatchId", batchId);
                existingLayerQuantity = Convert.ToDouble(command.ExecuteScalar());
            }

            double expectedLayerQuantity = Math.Round(
                batchQuantity - pendingSales, 8,
                MidpointRounding.AwayFromZero);

            if (expectedLayerQuantity < -0.00000001 ||
                Math.Abs(existingLayerQuantity - expectedLayerQuantity) > 0.00000001)
            {
                throw new InvalidOperationException(
                    "رصيد التشغيلة غير مغطى بطبقات تكلفة فعلية متطابقة مع الكمية المتاحة. " +
                    "تم إيقاف العملية لحماية دقة تكلفة المبيعات والأرباح. " +
                    "يجب تسجيل تكلفة الرصيد الافتتاحي أو تسويته بتكلفة موثقة؛ " +
                    "لا يُسمح باستخدام متوسط التكلفة أو آخر سعر شراء أو أي تكلفة تقديرية بديلًا.");
            }
        }

        /// <summary>
        /// Ensures that a batch has a complete cost-layer balance before a sale.
        /// Legacy fallback layers are permitted only for untracked products;
        /// tracked products must already have exact receipt/manual-add cost layers.
        /// </summary>
        public static void EnsureSaleCostLayerCoverage(
            SQLiteConnection c,
            SQLiteTransaction t,
            int productId,
            int batchId,
            int? activeAuditSessionId)
        {
            if (productId <= 0 || batchId <= 0)
                throw new ArgumentException("بيانات الصنف أو التشغيلة غير صحيحة.");

            if (IsUntrackedProduct(c, t, productId))
            {
                EnsureLegacyLayerCoverage(
                    c, t, productId, batchId, activeAuditSessionId);
            }

            double batchQuantity;
            using (var command = new SQLiteCommand(@"
SELECT Quantity
FROM Batches
WHERE Id=@B AND ProductId=@P;", c, t))
            {
                command.Parameters.AddWithValue("@B", batchId);
                command.Parameters.AddWithValue("@P", productId);
                object value = command.ExecuteScalar();
                if (value == null || value == DBNull.Value)
                    throw new InvalidOperationException("التشغيلة غير موجودة للتحقق من تغطية التكلفة.");
                batchQuantity = Convert.ToDouble(value);
            }

            double pendingSales = 0;
            if (activeAuditSessionId.HasValue)
            {
                using (var command = new SQLiteCommand(@"
SELECT COALESCE(SUM(Quantity),0)
FROM InventoryCountPendingMovements
WHERE SessionId=@S AND BatchId=@B
  AND MovementType='Sale'
  AND ProcessingStatus IN ('Pending','Failed');", c, t))
                {
                    command.Parameters.AddWithValue("@S", activeAuditSessionId.Value);
                    command.Parameters.AddWithValue("@B", batchId);
                    pendingSales = Convert.ToDouble(command.ExecuteScalar());
                }
            }

            double availableQuantity = Math.Round(
                batchQuantity - pendingSales, 8,
                MidpointRounding.AwayFromZero);
            double layeredQuantity;
            using (var command = new SQLiteCommand(@"
SELECT COALESCE(SUM(RemainingQuantity),0)
FROM InventoryCostLayers
WHERE ProductId=@P AND BatchId=@B AND RemainingQuantity>0;", c, t))
            {
                command.Parameters.AddWithValue("@P", productId);
                command.Parameters.AddWithValue("@B", batchId);
                layeredQuantity = Convert.ToDouble(command.ExecuteScalar());
            }

            if (availableQuantity < -0.00000001 ||
                Math.Abs(layeredQuantity - availableQuantity) > 0.00000001)
            {
                throw new InvalidOperationException(
                    IsUntrackedProduct(c, t, productId)
                        ? "طبقات تكلفة الصنف غير متطابقة مع رصيد التشغيلة قبل البيع؛ لا يمكن إنشاء تكلفة تقديرية أو استكمال البيع. تم إلغاء الفاتورة."
                        : "طبقات تكلفة التشغيلة غير مكتملة أو غير متطابقة مع رصيدها؛ لن يتم إنشاء تكلفة تقديرية، وتم إلغاء الفاتورة لحماية دقة الربح.");
            }
        }

        /// <summary>
        /// Applies a stock quantity variance to the untracked-product cost layers.
        /// The caller updates Batches.Quantity in the same transaction after this method succeeds.
        /// </summary>
        public static void ApplyQuantityVariance(
            SQLiteConnection c,
            SQLiteTransaction t,
            int productId,
            int batchId,
            double quantityDelta,
            double unitCost,
            bool countVariance,
            int? sourceRecordId,
            long? sourceItemId,
            int? activeAuditSessionId,
            string createdAt,
            string notes)
        {
            if (productId <= 0 || batchId <= 0)
                throw new ArgumentException("بيانات الصنف أو التشغيلة غير صحيحة.");

            if (double.IsNaN(quantityDelta) || double.IsInfinity(quantityDelta) ||
                Math.Abs(quantityDelta) <= 0.00000001)
                throw new ArgumentOutOfRangeException("quantityDelta");

            if (double.IsNaN(unitCost) || double.IsInfinity(unitCost) || unitCost < 0)
                throw new ArgumentOutOfRangeException("unitCost");


            // Cost layers are maintained for tracked and untracked products.
            // Keep the adjustment scoped to the exact batch and reject uncovered balances.
            double batchQuantity;
            using (var command = new SQLiteCommand(
                "SELECT Quantity FROM Batches WHERE Id=@B AND ProductId=@P;", c, t))
            {
                command.Parameters.AddWithValue("@B", batchId);
                command.Parameters.AddWithValue("@P", productId);
                object value = command.ExecuteScalar();
                if (value == null || value == DBNull.Value)
                    throw new InvalidOperationException("التشغيلة غير موجودة لتسوية طبقات التكلفة.");
                batchQuantity = Convert.ToDouble(value);
            }

            double pendingSales = 0;
            if (activeAuditSessionId.HasValue)
            {
                using (var command = new SQLiteCommand(@"
SELECT COALESCE(SUM(Quantity),0)
FROM InventoryCountPendingMovements
WHERE SessionId=@S AND BatchId=@B
  AND MovementType='Sale'
  AND ProcessingStatus IN ('Pending','Failed');", c, t))
                {
                    command.Parameters.AddWithValue("@S", activeAuditSessionId.Value);
                    command.Parameters.AddWithValue("@B", batchId);
                    pendingSales = Convert.ToDouble(command.ExecuteScalar());
                }
            }

            double layeredQuantity;
            using (var command = new SQLiteCommand(@"
SELECT COALESCE(SUM(RemainingQuantity),0)
FROM InventoryCostLayers
WHERE ProductId=@P AND BatchId=@B AND RemainingQuantity>0;", c, t))
            {
                command.Parameters.AddWithValue("@P", productId);
                command.Parameters.AddWithValue("@B", batchId);
                layeredQuantity = Convert.ToDouble(command.ExecuteScalar());
            }

            double expectedLayerQuantity = Math.Round(batchQuantity - pendingSales, 8,
                MidpointRounding.AwayFromZero);
            if (expectedLayerQuantity < -0.00000001 ||
                Math.Abs(layeredQuantity - expectedLayerQuantity) > 0.00000001)
                throw new InvalidOperationException(
                    "لا يمكن تسوية المخزون لأن طبقات التكلفة لا تطابق الرصيد. " +
                    "بيانات التشخيص: ProductId=" + productId.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    ", BatchId=" + batchId.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    ", رصيد التشغيلة=" + batchQuantity.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture) +
                    ", المبيعات المعلقة=" + pendingSales.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture) +
                    ", الرصيد المتوقع للطبقات=" + expectedLayerQuantity.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture) +
                    ", مجموع الطبقات الحالية=" + layeredQuantity.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture) +
                    ", الفرق=" + (layeredQuantity - expectedLayerQuantity).ToString("0.########", System.Globalization.CultureInfo.InvariantCulture) +
                    ". يجب مراجعة حركة المخزون والتكلفة أولاً.");

            string sourceType = countVariance ? "CountVariance" : "Adjustment";
            string movementType = countVariance
                ? "CountVariance"
                : quantityDelta > 0 ? "AdjustmentIncrease" : "AdjustmentDecrease";
            string referenceTable = countVariance ? "InventoryCountItems" : "Batches";
            int referenceId = sourceRecordId.HasValue ? sourceRecordId.Value : batchId;
            string timestamp = string.IsNullOrWhiteSpace(createdAt)
                ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
                : createdAt;

            if (quantityDelta > 0)
            {
                int layerId;
                using (var command = new SQLiteCommand(@"
INSERT INTO InventoryCostLayers
(ProductId,BatchId,SourceType,SourceRecordId,SourceItemId,
 ReceivedAt,UnitCost,OriginalQuantity,RemainingQuantity,CreatedAt)
VALUES(@P,@B,@ST,@SR,@SI,@D,@C,@Q,@Q,@D);
SELECT last_insert_rowid();", c, t))
                {
                    command.Parameters.AddWithValue("@P", productId);
                    command.Parameters.AddWithValue("@B", batchId);
                    command.Parameters.AddWithValue("@ST", sourceType);
                    command.Parameters.AddWithValue("@SR",
                        sourceRecordId.HasValue ? (object)sourceRecordId.Value : DBNull.Value);
                    command.Parameters.AddWithValue("@SI",
                        sourceItemId.HasValue ? (object)sourceItemId.Value : DBNull.Value);
                    command.Parameters.AddWithValue("@D", timestamp);
                    command.Parameters.AddWithValue("@C", unitCost);
                    command.Parameters.AddWithValue("@Q", quantityDelta);
                    layerId = Convert.ToInt32(command.ExecuteScalar());
                }

                InsertCostMovement(c, t, layerId, productId, movementType,
                    quantityDelta, unitCost, referenceTable, referenceId,
                    sourceItemId, notes, timestamp);
                return;
            }

            double remainingToRemove = Math.Round(-quantityDelta, 8,
                MidpointRounding.AwayFromZero);
            var layers = new System.Collections.Generic.List<CostLayerCandidate>();
            using (var command = new SQLiteCommand(@"
SELECT Id,UnitCost,RemainingQuantity
FROM InventoryCostLayers
WHERE ProductId=@P AND BatchId=@B AND RemainingQuantity>0
ORDER BY ReceivedAt,Id;", c, t))
            {
                command.Parameters.AddWithValue("@P", productId);
                command.Parameters.AddWithValue("@B", batchId);
                using (var reader = command.ExecuteReader())
                    while (reader.Read())
                        layers.Add(new CostLayerCandidate
                        {
                            Id = Convert.ToInt32(reader["Id"]),
                            UnitCost = Convert.ToDouble(reader["UnitCost"]),
                            RemainingQuantity = Convert.ToDouble(reader["RemainingQuantity"])
                        });
            }

            foreach (var layer in layers)
            {
                if (remainingToRemove <= 0.00000001)
                    break;

                double take = Math.Round(Math.Min(remainingToRemove, layer.RemainingQuantity),
                    8, MidpointRounding.AwayFromZero);
                if (take <= 0.00000001)
                    continue;

                using (var command = new SQLiteCommand(@"
UPDATE InventoryCostLayers
SET RemainingQuantity=CASE
    WHEN RemainingQuantity-@Q<=0.00000001 THEN 0
    ELSE RemainingQuantity-@Q END
WHERE Id=@I AND RemainingQuantity+0.00000001>=@Q;", c, t))
                {
                    command.Parameters.AddWithValue("@Q", take);
                    command.Parameters.AddWithValue("@I", layer.Id);
                    if (command.ExecuteNonQuery() != 1)
                        throw new InvalidOperationException("تغيرت طبقة التكلفة أثناء تسوية العجز.");
                }

                InsertCostMovement(c, t, layer.Id, productId, movementType,
                    -take, layer.UnitCost, referenceTable, referenceId,
                    sourceItemId, notes, timestamp);
                remainingToRemove = Math.Round(remainingToRemove - take, 8,
                    MidpointRounding.AwayFromZero);
            }

            if (remainingToRemove > 0.00000001)
                throw new InvalidOperationException(
                    "طبقات التكلفة لا تغطي كمية العجز المطلوب تسويتها؛ تم إلغاء العملية.");
        }

        /// <summary>
        /// Records the original cost of a manually created batch.
        /// The layer is created immediately, but can remain unavailable until
        /// the related inventory-audit movement is processed.
        /// </summary>
        public static void RecordManualBatchAddition(
            SQLiteConnection c, SQLiteTransaction t,
            int productId, int batchId, double unitCost, double quantity,
            string createdAt, bool deferUntilAuditMovementProcessed)
        {
            if (productId <= 0 || batchId <= 0)
                throw new ArgumentException("بيانات الصنف أو التشغيلة اليدوية غير صحيحة.");
            if (double.IsNaN(unitCost) || double.IsInfinity(unitCost) || unitCost < 0)
                throw new ArgumentOutOfRangeException("unitCost");
            if (double.IsNaN(quantity) || double.IsInfinity(quantity) || quantity <= 0)
                throw new ArgumentOutOfRangeException("quantity");

            string timestamp = string.IsNullOrWhiteSpace(createdAt)
                ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss",
                    System.Globalization.CultureInfo.InvariantCulture)
                : createdAt;

            int layerId;
            using (var command = new SQLiteCommand(@"
INSERT INTO InventoryCostLayers
(ProductId,BatchId,SourceType,SourceRecordId,SourceItemId,
 ReceivedAt,UnitCost,OriginalQuantity,RemainingQuantity,CreatedAt)
VALUES(@P,@B,'ManualAdd',@B,NULL,@D,@C,@Q,
       CASE WHEN @Defer=1 THEN 0 ELSE @Q END,@D);
SELECT last_insert_rowid();", c, t))
            {
                command.Parameters.AddWithValue("@P", productId);
                command.Parameters.AddWithValue("@B", batchId);
                command.Parameters.AddWithValue("@D", timestamp);
                command.Parameters.AddWithValue("@C", unitCost);
                command.Parameters.AddWithValue("@Q", quantity);
                command.Parameters.AddWithValue("@Defer",
                    deferUntilAuditMovementProcessed ? 1 : 0);
                layerId = Convert.ToInt32(command.ExecuteScalar());
            }

            if (!deferUntilAuditMovementProcessed)
            {
                InsertCostMovement(c, t, layerId, productId, "ManualAddReceipt",
                    quantity, unitCost, "Batches", batchId, null,
                    "إضافة تشغيلة يدوية", timestamp);
            }
        }

        /// <summary>
        /// Activates the exact deferred cost layer created for a manual batch addition.
        /// </summary>
        public static void ActivateDeferredManualBatchAddition(
            SQLiteConnection c, SQLiteTransaction t,
            int productId, int batchId, double quantity, string createdAt)
        {
            if (productId <= 0 || batchId <= 0)
                throw new ArgumentException("بيانات تفعيل تكلفة التشغيلة اليدوية غير صحيحة.");
            if (double.IsNaN(quantity) || double.IsInfinity(quantity) || quantity <= 0)
                throw new ArgumentOutOfRangeException("quantity");

            int layerId;
            double unitCost;
            double originalQuantity;
            double remainingQuantity;

            using (var command = new SQLiteCommand(@"
SELECT Id,UnitCost,OriginalQuantity,RemainingQuantity
FROM InventoryCostLayers
WHERE SourceType='ManualAdd'
  AND SourceRecordId=@B
  AND ProductId=@P
  AND BatchId=@B
ORDER BY Id;", c, t))
            {
                command.Parameters.AddWithValue("@B", batchId);
                command.Parameters.AddWithValue("@P", productId);
                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read())
                        throw new InvalidOperationException(
                            "طبقة تكلفة الإضافة اليدوية المؤجلة غير موجودة.");

                    layerId = Convert.ToInt32(reader["Id"]);
                    unitCost = Convert.ToDouble(reader["UnitCost"]);
                    originalQuantity = Convert.ToDouble(reader["OriginalQuantity"]);
                    remainingQuantity = Convert.ToDouble(reader["RemainingQuantity"]);

                    if (reader.Read())
                        throw new InvalidOperationException(
                            "يوجد أكثر من طبقة تكلفة مرتبطة بالإضافة اليدوية نفسها؛ تم إيقاف التفعيل لمنع ازدواج التكلفة.");
                }
            }

            if (double.IsNaN(unitCost) || double.IsInfinity(unitCost) || unitCost < 0 ||
                Math.Abs(originalQuantity - quantity) > 0.00000001 ||
                Math.Abs(remainingQuantity) > 0.00000001)
            {
                throw new InvalidOperationException(
                    "كمية أو تكلفة طبقة الإضافة اليدوية لا تطابق الحركة المعلقة، أو أن الطبقة سبق تفعيلها؛ تم إيقاف اعتماد الحركة.");
            }

            using (var command = new SQLiteCommand(@"
UPDATE InventoryCostLayers
SET RemainingQuantity=RemainingQuantity+@Q
WHERE Id=@I
  AND ProductId=@P
  AND BatchId=@B
  AND SourceType='ManualAdd'
  AND SourceRecordId=@B
  AND ABS(OriginalQuantity-@Q)<=0.00000001
  AND ABS(RemainingQuantity)<=0.00000001;", c, t))
            {
                command.Parameters.AddWithValue("@Q", quantity);
                command.Parameters.AddWithValue("@I", layerId);
                command.Parameters.AddWithValue("@P", productId);
                command.Parameters.AddWithValue("@B", batchId);
                if (command.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException(
                        "تعذر تفعيل طبقة تكلفة الإضافة اليدوية؛ تغيرت بياناتها أو تم تفعيلها سابقًا.");
            }

            InsertCostMovement(c, t, layerId, productId, "ManualAddReceipt",
                quantity, unitCost, "Batches", batchId, null,
                "ترحيل إضافة تشغيلة يدوية بعد انتهاء الجرد",
                string.IsNullOrWhiteSpace(createdAt) ? "" : createdAt);
        }

        public static void RecordPurchaseReceipt(
            SQLiteConnection connection,
            SQLiteTransaction transaction,
            int productId,
            int batchId,
            int invoiceId,
            int purchaseItemId,
            string receivedAt,
            double unitCost,
            double quantity,
            bool deferUntilAuditMovementProcessed)
        {
            if (productId <= 0 || batchId <= 0 ||
                invoiceId <= 0 || purchaseItemId <= 0)
                throw new ArgumentException("بيانات طبقة تكلفة الشراء غير صحيحة.");

            if (double.IsNaN(unitCost) || double.IsInfinity(unitCost) ||
                unitCost < 0)
                throw new ArgumentOutOfRangeException("unitCost");

            if (double.IsNaN(quantity) || double.IsInfinity(quantity) ||
                quantity <= 0)
                throw new ArgumentOutOfRangeException("quantity");

            int costLayerId;

            using (var command = new SQLiteCommand(@"
INSERT INTO InventoryCostLayers
(
    ProductId,
    BatchId,
    SourceType,
    SourceRecordId,
    SourceItemId,
    ReceivedAt,
    UnitCost,
    OriginalQuantity,
    RemainingQuantity,
    CreatedAt
)
VALUES
(
    @ProductId,
    @BatchId,
    'Purchase',
    @InvoiceId,
    @PurchaseItemId,
    @ReceivedAt,
    @UnitCost,
    @Quantity,
    CASE WHEN @Defer = 1 THEN 0 ELSE @Quantity END,
    @CreatedAt
);
SELECT last_insert_rowid();",
                connection,
                transaction))
            {
                command.Parameters.AddWithValue("@ProductId", productId);
                command.Parameters.AddWithValue("@BatchId", batchId);
                command.Parameters.AddWithValue("@InvoiceId", invoiceId);
                command.Parameters.AddWithValue("@PurchaseItemId", purchaseItemId);
                command.Parameters.AddWithValue("@ReceivedAt", receivedAt);
                command.Parameters.AddWithValue("@UnitCost", unitCost);
                command.Parameters.AddWithValue("@Quantity", quantity);
                command.Parameters.AddWithValue("@Defer", deferUntilAuditMovementProcessed ? 1 : 0);
                command.Parameters.AddWithValue("@CreatedAt", receivedAt);

                costLayerId = Convert.ToInt32(command.ExecuteScalar());
            }

            if (!deferUntilAuditMovementProcessed)
            {
                using (var command = new SQLiteCommand(@"
    INSERT INTO InventoryCostLayerMovements
    (
        CostLayerId,
        ProductId,
        MovementType,
        QuantityChange,
        UnitCost,
        ReferenceTable,
        ReferenceId,
        ReferenceItemId,
        Notes,
        CreatedAt
    )
    VALUES
    (
        @CostLayerId,
        @ProductId,
        'Receipt',
        @Quantity,
        @UnitCost,
        'PurchaseInvoiceItems',
        @InvoiceId,
        @PurchaseItemId,
        'استلام فاتورة شراء',
        @CreatedAt
    );",
                    connection,
                    transaction))
                {
                    command.Parameters.AddWithValue("@CostLayerId", costLayerId);
                    command.Parameters.AddWithValue("@ProductId", productId);
                    command.Parameters.AddWithValue("@Quantity", quantity);
                    command.Parameters.AddWithValue("@UnitCost", unitCost);
                    command.Parameters.AddWithValue("@InvoiceId", invoiceId);
                    command.Parameters.AddWithValue("@PurchaseItemId", purchaseItemId);
                    command.Parameters.AddWithValue("@CreatedAt", receivedAt);
                    command.ExecuteNonQuery();
                }

            }
        }
        public static void ActivateDeferredPurchaseReceipt(
            SQLiteConnection c, SQLiteTransaction t,
            int purchaseItemId, double quantity, string createdAt)
        {
            int layerId, productId;
            double unitCost;
            using (var cmd = new SQLiteCommand(@"
SELECT Id,ProductId,UnitCost FROM InventoryCostLayers
WHERE SourceType='Purchase' AND SourceItemId=@I LIMIT 1;", c, t))
            {
                cmd.Parameters.AddWithValue("@I", purchaseItemId);
                using (var rd = cmd.ExecuteReader())
                {
                    if (!rd.Read())
                        throw new InvalidOperationException("طبقة تكلفة استلام الشراء المؤجلة غير موجودة؛ تم إيقاف اعتماد حركة المخزون لحماية تطابق الكمية والتكلفة.");
                    layerId = Convert.ToInt32(rd["Id"]);
                    productId = Convert.ToInt32(rd["ProductId"]);
                    unitCost = Convert.ToDouble(rd["UnitCost"]);
                }
            }
            using (var cmd = new SQLiteCommand(@"
UPDATE InventoryCostLayers
SET RemainingQuantity=RemainingQuantity+@Q
WHERE Id=@I AND OriginalQuantity+0.00000001>=RemainingQuantity+@Q;", c, t))
            {
                cmd.Parameters.AddWithValue("@Q", quantity);
                cmd.Parameters.AddWithValue("@I", layerId);
                if (cmd.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("تعذر تفعيل طبقة تكلفة الشراء بعد انتهاء الجرد.");
            }
            InsertCostMovement(c, t, layerId, productId, "Receipt", quantity, unitCost,
                "PurchaseInvoiceItems", purchaseItemId, purchaseItemId,
                "ترحيل استلام شراء بعد الجرد", createdAt);
        }


        public static void RestoreSaleReturnCostLayers(
            SQLiteConnection c, SQLiteTransaction t,
            int invoiceItemId, int returnBatchAllocationId, int batchId,
            double quantity, bool restocked, string createdAt)
        {
            if (invoiceItemId <= 0 || returnBatchAllocationId <= 0 || batchId <= 0)
                throw new ArgumentException("بيانات تخصيص تكلفة المرتجع غير صحيحة.");
            if (double.IsNaN(quantity) || double.IsInfinity(quantity) || quantity <= 0)
                throw new ArgumentOutOfRangeException("quantity");

            using (var productCommand = new SQLiteCommand(
                "SELECT ProductId FROM SalesInvoiceItems WHERE Id=@InvoiceItemId;", c, t))
            {
                productCommand.Parameters.AddWithValue("@InvoiceItemId", invoiceItemId);
                object productValue = productCommand.ExecuteScalar();
                if (productValue == null || productValue == DBNull.Value)
                    throw new InvalidOperationException("بند فاتورة البيع الأصلي غير موجود.");

                int productId = Convert.ToInt32(productValue);

                // تأكيد أن تخصيص المرتجع يعود لنفس بند البيع ونفس التشغيلة والكمية.
                using (var allocationValidation = new SQLiteCommand(@"
SELECT COUNT(*)
FROM SalesReturnBatchAllocations rba
INNER JOIN SalesReturnItems sri ON sri.Id = rba.ReturnItemId
WHERE rba.Id = @ReturnBatchAllocationId
  AND rba.BatchId = @BatchId
  AND sri.InvoiceItemId = @InvoiceItemId
  AND ABS(rba.Quantity - @Quantity) <= 0.00000001;", c, t))
                {
                    allocationValidation.Parameters.AddWithValue("@ReturnBatchAllocationId", returnBatchAllocationId);
                    allocationValidation.Parameters.AddWithValue("@BatchId", batchId);
                    allocationValidation.Parameters.AddWithValue("@InvoiceItemId", invoiceItemId);
                    allocationValidation.Parameters.AddWithValue("@Quantity", quantity);

                    if (Convert.ToInt32(allocationValidation.ExecuteScalar()) != 1)
                        throw new InvalidOperationException(
                            "تخصيص المرتجع لا يرتبط ببند البيع والتشغيلة والكمية المحددة؛ تم إلغاء العملية.");
                }

                double originalBatchQuantity;
                double originalCostAllocationQuantity;
                double validCostLayerAllocationQuantity;
                double matchingCostValueAllocationQuantity;
                using (var validation = new SQLiteCommand(@"
SELECT
    (SELECT COALESCE(SUM(sba.Quantity),0)
     FROM SalesInvoiceBatchAllocations sba
     WHERE sba.InvoiceItemId=@InvoiceItemId AND sba.BatchId=@BatchId),
    (SELECT COALESCE(SUM(sca.Quantity),0)
     FROM SalesInvoiceBatchAllocations sba
     INNER JOIN SalesInvoiceCostAllocations sca
         ON sca.InvoiceBatchAllocationId=sba.Id
     WHERE sba.InvoiceItemId=@InvoiceItemId AND sba.BatchId=@BatchId),
    (SELECT COALESCE(SUM(sca.Quantity),0)
     FROM SalesInvoiceBatchAllocations sba
     INNER JOIN SalesInvoiceCostAllocations sca
         ON sca.InvoiceBatchAllocationId=sba.Id
     INNER JOIN InventoryCostLayers scl
         ON scl.Id=sca.CostLayerId
        AND scl.ProductId=@ProductId
        AND scl.BatchId=@BatchId
     WHERE sba.InvoiceItemId=@InvoiceItemId AND sba.BatchId=@BatchId),
    (SELECT COALESCE(SUM(sca.Quantity),0)
     FROM SalesInvoiceBatchAllocations sba
     INNER JOIN SalesInvoiceCostAllocations sca ON sca.InvoiceBatchAllocationId=sba.Id
     INNER JOIN InventoryCostLayers scl ON scl.Id=sca.CostLayerId
        AND scl.ProductId=@ProductId AND scl.BatchId=@BatchId
     WHERE sba.InvoiceItemId=@InvoiceItemId AND sba.BatchId=@BatchId
       AND ABS(sca.UnitCost-scl.UnitCost)<=0.00000001);", c, t))
                {
                    validation.Parameters.AddWithValue("@InvoiceItemId", invoiceItemId);
                    validation.Parameters.AddWithValue("@BatchId", batchId);
                    validation.Parameters.AddWithValue("@ProductId", productId);
                    using (var reader = validation.ExecuteReader())
                    {
                        reader.Read();
                        originalBatchQuantity = Convert.ToDouble(reader[0]);
                        originalCostAllocationQuantity = Convert.ToDouble(reader[1]);
                        validCostLayerAllocationQuantity = Convert.ToDouble(reader[2]);
                        matchingCostValueAllocationQuantity = Convert.ToDouble(reader[3]);
                    }
                }

                if (originalBatchQuantity <= 0.00000001 ||
                    Math.Abs(originalBatchQuantity - originalCostAllocationQuantity) > 0.00000001 ||
                    Math.Abs(originalCostAllocationQuantity - validCostLayerAllocationQuantity) > 0.00000001 ||
                    Math.Abs(validCostLayerAllocationQuantity - matchingCostValueAllocationQuantity) > 0.00000001)
                    throw new InvalidOperationException(
                        "تخصيصات تكلفة البيع الأصلية للصنف غير موجودة أو غير مكتملة؛ " +
                        "لا يمكن اعتماد المرتجع أو إعادة الكمية للمخزون.");

                var allocations = new System.Collections.Generic.List<ReturnCostAllocationCandidate>();
                using (var command = new SQLiteCommand(@"
SELECT sca.Id,sca.CostLayerId,sca.UnitCost,scl.UnitCost AS LayerUnitCost,
       sca.Quantity-COALESCE((
           SELECT SUM(rca.Quantity) FROM SalesReturnCostAllocations rca
           WHERE rca.SourceSalesCostAllocationId=sca.Id
       ),0) AS RemainingQuantity,
       COALESCE((
           SELECT SUM(rca.Quantity) FROM SalesReturnCostAllocations rca
           WHERE rca.SourceSalesCostAllocationId=sca.Id
       ),0) AS PreviouslyReturnedQuantity
FROM SalesInvoiceCostAllocations sca
INNER JOIN SalesInvoiceBatchAllocations sba ON sba.Id=sca.InvoiceBatchAllocationId
INNER JOIN InventoryCostLayers scl
    ON scl.Id=sca.CostLayerId
   AND scl.ProductId=@ProductId
   AND scl.BatchId=@BatchId
WHERE sba.InvoiceItemId=@InvoiceItemId AND sba.BatchId=@BatchId
ORDER BY sba.Id,sca.Id;", c, t))
                {
                    command.Parameters.AddWithValue("@InvoiceItemId", invoiceItemId);
                    command.Parameters.AddWithValue("@BatchId", batchId);
                    command.Parameters.AddWithValue("@ProductId", productId);
                    using (var reader = command.ExecuteReader())
                        while (reader.Read())
                        {
                            double remainingQuantity = Convert.ToDouble(reader["RemainingQuantity"]);
                            double previouslyReturnedQuantity = Convert.ToDouble(reader["PreviouslyReturnedQuantity"]);
                            if (Math.Abs(Convert.ToDouble(reader["UnitCost"]) - Convert.ToDouble(reader["LayerUnitCost"])) > 0.00000001)
                                throw new InvalidOperationException("تكلفة تخصيص البيع لا تطابق تكلفة طبقة المخزون الأصلية؛ تم إلغاء المرتجع.");
                            if (remainingQuantity < -0.00000001)
                                throw new InvalidOperationException(
                                    "إجمالي المرتجعات السابقة تجاوز كمية تخصيص تكلفة البيع الأصلية.");
                            allocations.Add(new ReturnCostAllocationCandidate
                            {
                                SourceSalesCostAllocationId = Convert.ToInt32(reader["Id"]),
                                CostLayerId = Convert.ToInt32(reader["CostLayerId"]),
                                UnitCost = Convert.ToDouble(reader["UnitCost"]),
                                RemainingQuantity = Math.Max(0, remainingQuantity),
                                PreviouslyReturnedQuantity = previouslyReturnedQuantity
                            });
                        }
                }

                if (allocations.Count == 0)
                    throw new InvalidOperationException(
                        "لا توجد تخصيصات تكلفة أصلية صالحة مرتبطة بالصنف والتشغيلة؛ تم إلغاء المرتجع.");

                double remaining = Math.Round(quantity, 8, MidpointRounding.AwayFromZero);
                foreach (var allocation in allocations)
                {
                    if (remaining <= 0.00000001) break;
                    if (allocation.RemainingQuantity <= 0.00000001) continue;
                    double take = Math.Round(Math.Min(remaining, allocation.RemainingQuantity),
                        8, MidpointRounding.AwayFromZero);
                    if (take <= 0.00000001) continue;

                    if (restocked)
                    {
                        using (var update = new SQLiteCommand(@"
UPDATE InventoryCostLayers
SET RemainingQuantity=RemainingQuantity+@Q
WHERE Id=@LayerId AND ProductId=@ProductId
  AND OriginalQuantity+0.00000001>=RemainingQuantity+@Q;", c, t))
                        {
                            update.Parameters.AddWithValue("@Q", take);
                            update.Parameters.AddWithValue("@LayerId", allocation.CostLayerId);
                            update.Parameters.AddWithValue("@ProductId", productId);
                            if (update.ExecuteNonQuery() != 1)
                                throw new InvalidOperationException("تعذر إعادة تكلفة المرتجع إلى طبقة التكلفة الأصلية.");
                        }
                        InsertCostMovement(c, t, allocation.CostLayerId, productId, "SaleReturn",
                            take, allocation.UnitCost, "SalesReturnBatchAllocations",
                            returnBatchAllocationId, allocation.SourceSalesCostAllocationId,
                            "إعادة تكلفة مرتجع إلى طبقة البيع الأصلية", createdAt);
                    }

                    using (var insert = new SQLiteCommand(@"
INSERT INTO SalesReturnCostAllocations
(ReturnBatchAllocationId,SourceSalesCostAllocationId,CostLayerId,
 Quantity,UnitCost,Restocked,CreatedAt)
VALUES(@ReturnAllocationId,@SourceAllocationId,@LayerId,
       @Q,@Cost,@Restocked,@CreatedAt);", c, t))
                    {
                        insert.Parameters.AddWithValue("@ReturnAllocationId", returnBatchAllocationId);
                        insert.Parameters.AddWithValue("@SourceAllocationId", allocation.SourceSalesCostAllocationId);
                        insert.Parameters.AddWithValue("@LayerId", allocation.CostLayerId);
                        insert.Parameters.AddWithValue("@Q", take);
                        insert.Parameters.AddWithValue("@Cost", allocation.UnitCost);
                        insert.Parameters.AddWithValue("@Restocked", restocked ? 1 : 0);
                        insert.Parameters.AddWithValue("@CreatedAt", createdAt ?? "");
                        insert.ExecuteNonQuery();
                    }
                    remaining = Math.Round(remaining - take, 8, MidpointRounding.AwayFromZero);
                }

                if (remaining > 0.00000001)
                    throw new InvalidOperationException(
                        "تخصيصات تكلفة البيع الأصلية لا تغطي كمية المرتجع؛ تم إلغاء العملية لحماية دقة التكلفة.");
            }
        }

        public static void ActivateDeferredSaleReturnCostLayers(
            SQLiteConnection c, SQLiteTransaction t,
            int returnBatchAllocationId, string createdAt)
        {
            if (returnBatchAllocationId <= 0) throw new ArgumentOutOfRangeException("returnBatchAllocationId");
            int total, pending, batchRestocked;
            double allocatedCostQuantity, returnBatchQuantity;
            using (var cmd = new SQLiteCommand(@"
SELECT
    (SELECT COUNT(*) FROM SalesReturnCostAllocations WHERE ReturnBatchAllocationId=@I),
    (SELECT COUNT(*) FROM SalesReturnCostAllocations WHERE ReturnBatchAllocationId=@I AND Restocked=0),
    (SELECT COALESCE(SUM(Quantity),0) FROM SalesReturnCostAllocations WHERE ReturnBatchAllocationId=@I),
    (SELECT Quantity FROM SalesReturnBatchAllocations WHERE Id=@I),
    (SELECT Restocked FROM SalesReturnBatchAllocations WHERE Id=@I);", c, t))
            {
                cmd.Parameters.AddWithValue("@I", returnBatchAllocationId);
                using (var rd = cmd.ExecuteReader())
                {
                    if (!rd.Read() || rd.IsDBNull(3) || rd.IsDBNull(4))
                        throw new InvalidOperationException("تخصيص المرتجع المرتبط بتفعيل التكلفة غير موجود.");
                    total = Convert.ToInt32(rd[0]);
                    pending = Convert.ToInt32(rd[1]);
                    allocatedCostQuantity = Convert.ToDouble(rd[2]);
                    returnBatchQuantity = Convert.ToDouble(rd[3]);
                    batchRestocked = Convert.ToInt32(rd[4]);
                }
            }
            if (total == 0 ||
                Math.Abs(allocatedCostQuantity - returnBatchQuantity) > 0.00000001)
                throw new InvalidOperationException(
                    "تخصيصات تكلفة المرتجع غير موجودة أو لا تغطي كامل كمية المرتجع؛ لا يمكن تفعيلها.");
            if (batchRestocked != 1)
                throw new InvalidOperationException("لا يمكن تفعيل تكلفة مرتجع لم تتم إعادته فعليًا للمخزون.");
            if (pending == 0) return;

            var items = new System.Collections.Generic.List<DeferredReturnCostAllocation>();
            using (var cmd = new SQLiteCommand(@"
SELECT rca.Id,rca.CostLayerId,rca.SourceSalesCostAllocationId,rca.Quantity,rca.UnitCost,
       scl.ProductId,scl.BatchId,scl.UnitCost AS LayerUnitCost,
       si.ProductId AS SourceProductId,sri.InvoiceItemId AS ReturnInvoiceItemId,
       sba.InvoiceItemId AS SourceInvoiceItemId,sba.BatchId AS SourceBatchId,
       sca.CostLayerId AS SourceCostLayerId,sca.UnitCost AS SourceUnitCost,rba.Restocked
FROM SalesReturnCostAllocations rca
LEFT JOIN InventoryCostLayers scl ON scl.Id=rca.CostLayerId
LEFT JOIN SalesReturnBatchAllocations rba ON rba.Id=rca.ReturnBatchAllocationId
LEFT JOIN SalesReturnItems sri ON sri.Id=rba.ReturnItemId
LEFT JOIN SalesInvoiceItems si ON si.Id=sri.InvoiceItemId
LEFT JOIN SalesInvoiceCostAllocations sca ON sca.Id=rca.SourceSalesCostAllocationId
LEFT JOIN SalesInvoiceBatchAllocations sba ON sba.Id=sca.InvoiceBatchAllocationId
WHERE rca.ReturnBatchAllocationId=@I AND rca.Restocked=0 ORDER BY rca.Id;", c, t))
            {
                cmd.Parameters.AddWithValue("@I", returnBatchAllocationId);
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read())
                    {
                        string[] fields = { "ProductId", "BatchId", "SourceProductId", "ReturnInvoiceItemId", "SourceInvoiceItemId", "SourceBatchId", "SourceCostLayerId" };
                        foreach (string field in fields) if (rd[field] == DBNull.Value)
                            throw new InvalidOperationException("مرجع تخصيص تكلفة المرتجع غير مكتمل أو غير صالح.");
                        int product = Convert.ToInt32(rd["ProductId"]), batch = Convert.ToInt32(rd["BatchId"]);
                        int sourceProduct = Convert.ToInt32(rd["SourceProductId"]), sourceBatch = Convert.ToInt32(rd["SourceBatchId"]);
                        int returnInvoiceItem = Convert.ToInt32(rd["ReturnInvoiceItemId"]), sourceInvoiceItem = Convert.ToInt32(rd["SourceInvoiceItemId"]);
                        int layer = Convert.ToInt32(rd["CostLayerId"]), sourceLayer = Convert.ToInt32(rd["SourceCostLayerId"]);
                        double layerCost = Convert.ToDouble(rd["LayerUnitCost"]), sourceCost = Convert.ToDouble(rd["SourceUnitCost"]), returnCost = Convert.ToDouble(rd["UnitCost"]);
                        if (Convert.ToInt32(rd["Restocked"]) != 1 || product != sourceProduct || batch != sourceBatch ||
                           returnInvoiceItem != sourceInvoiceItem || layer != sourceLayer ||
                           Math.Abs(layerCost - sourceCost) > 0.00000001 || Math.Abs(layerCost - returnCost) > 0.00000001)
                            throw new InvalidOperationException("طبقة تكلفة المرتجع لا تطابق الصنف أو التشغيلة أو تكلفة تخصيص البيع الأصلي.");
                        items.Add(new DeferredReturnCostAllocation
                        {
                            Id = Convert.ToInt32(rd["Id"]),
                            CostLayerId = layer,
                            SourceSalesCostAllocationId = Convert.ToInt32(rd["SourceSalesCostAllocationId"]),
                            ProductId = product,
                            BatchId = batch,
                            Quantity = Convert.ToDouble(rd["Quantity"]),
                            UnitCost = returnCost
                        });
                    }
            }
            if (items.Count != pending) throw new InvalidOperationException("تعذر التحقق من جميع تخصيصات تكلفة المرتجع المؤجل.");
            foreach (var item in items)
            {
                using (var update = new SQLiteCommand(@"
UPDATE InventoryCostLayers SET RemainingQuantity=RemainingQuantity+@Q
WHERE Id=@L AND ProductId=@P AND BatchId=@B
AND OriginalQuantity+0.00000001>=RemainingQuantity+@Q;", c, t))
                {
                    update.Parameters.AddWithValue("@Q", item.Quantity); update.Parameters.AddWithValue("@L", item.CostLayerId);
                    update.Parameters.AddWithValue("@P", item.ProductId); update.Parameters.AddWithValue("@B", item.BatchId);
                    if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException("تعذر ترحيل تكلفة المرتجع المؤجل إلى طبقة التكلفة الأصلية.");
                }
                InsertCostMovement(c, t, item.CostLayerId, item.ProductId, "SaleReturn", item.Quantity, item.UnitCost,
                    "SalesReturnBatchAllocations", returnBatchAllocationId, item.SourceSalesCostAllocationId,
                    "ترحيل تكلفة مرتجع بعد اعتماد الجرد", createdAt);
                using (var mark = new SQLiteCommand("UPDATE SalesReturnCostAllocations SET Restocked=1 WHERE Id=@Id AND Restocked=0;", c, t))
                {
                    mark.Parameters.AddWithValue("@Id", item.Id);
                    if (mark.ExecuteNonQuery() != 1) throw new InvalidOperationException("تغيرت حالة تخصيص تكلفة المرتجع أثناء ترحيله.");
                }
            }
        }

        private sealed class ReturnCostAllocationCandidate
        {
            public int SourceSalesCostAllocationId { get; set; }
            public int CostLayerId { get; set; }
            public double UnitCost { get; set; }
            public double RemainingQuantity { get; set; }
            public double PreviouslyReturnedQuantity { get; set; }
        }

        private sealed class DeferredReturnCostAllocation
        {
            public int Id { get; set; }
            public int CostLayerId { get; set; }
            public int SourceSalesCostAllocationId { get; set; }
            public int ProductId { get; set; }
            public int BatchId { get; set; }
            public double Quantity { get; set; }
            public double UnitCost { get; set; }
        }

        public static void AllocateSaleCostLayers(
            SQLiteConnection c, SQLiteTransaction t,
            int productId, int batchId, int allocationId, long invoiceItemId,
            double quantity, double availableBeforeSale, string createdAt)
        {
            double layered;
            using (var cmd = new SQLiteCommand(@"
SELECT COALESCE(SUM(RemainingQuantity),0)
FROM InventoryCostLayers
WHERE ProductId=@P AND BatchId=@B AND RemainingQuantity>0;", c, t))
            {
                cmd.Parameters.AddWithValue("@P", productId);
                cmd.Parameters.AddWithValue("@B", batchId);
                layered = Convert.ToDouble(cmd.ExecuteScalar());
            }

            double gap = Math.Round(availableBeforeSale - layered, 8);
            if (Math.Abs(gap) > 0.00000001)
                throw new InvalidOperationException(
                    "طبقات تكلفة الصنف غير متطابقة مع رصيد التشغيلة قبل البيع؛ " +
                    "لا يمكن إنشاء تكلفة تقديرية أو استكمال البيع. تم إلغاء الفاتورة.");

            var layers = new System.Collections.Generic.List<CostLayerCandidate>();
            using (var cmd = new SQLiteCommand(@"
SELECT Id,UnitCost,RemainingQuantity FROM InventoryCostLayers
WHERE ProductId=@P AND BatchId=@B AND RemainingQuantity>0
ORDER BY ReceivedAt,Id;", c, t))
            {
                cmd.Parameters.AddWithValue("@P", productId);
                cmd.Parameters.AddWithValue("@B", batchId);
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read()) layers.Add(new CostLayerCandidate
                    {
                        Id = Convert.ToInt32(rd["Id"]),
                        UnitCost = Convert.ToDouble(rd["UnitCost"]),
                        RemainingQuantity = Convert.ToDouble(rd["RemainingQuantity"])
                    });
            }

            double remaining = quantity;
            foreach (var layer in layers)
            {
                if (remaining <= 0.00000001) break;
                double take = Math.Min(remaining, layer.RemainingQuantity);
                if (take <= 0.00000001) continue;
                using (var cmd = new SQLiteCommand(@"
UPDATE InventoryCostLayers
SET RemainingQuantity=CASE WHEN RemainingQuantity-@Q<=0.00000001 THEN 0
 ELSE RemainingQuantity-@Q END
WHERE Id=@I AND RemainingQuantity+0.00000001>=@Q;", c, t))
                {
                    cmd.Parameters.AddWithValue("@Q", take);
                    cmd.Parameters.AddWithValue("@I", layer.Id);
                    if (cmd.ExecuteNonQuery() != 1)
                        throw new InvalidOperationException("تغير رصيد طبقة التكلفة أثناء تسجيل البيع.");
                }
                using (var cmd = new SQLiteCommand(@"
INSERT INTO SalesInvoiceCostAllocations
(InvoiceBatchAllocationId,CostLayerId,Quantity,UnitCost,CreatedAt)
VALUES(@A,@L,@Q,@C,@D);", c, t))
                {
                    cmd.Parameters.AddWithValue("@A", allocationId);
                    cmd.Parameters.AddWithValue("@L", layer.Id);
                    cmd.Parameters.AddWithValue("@Q", take);
                    cmd.Parameters.AddWithValue("@C", layer.UnitCost);
                    cmd.Parameters.AddWithValue("@D", createdAt);
                    cmd.ExecuteNonQuery();
                }
                InsertCostMovement(c, t, layer.Id, productId, "Sale", -take, layer.UnitCost,
                    "SalesInvoiceBatchAllocations", allocationId, invoiceItemId,
                    "صرف تكلفة بيع FIFO", createdAt);
                remaining = Math.Round(remaining - take, 8);
            }
            if (remaining > 0.00000001)
                throw new InvalidOperationException(
                    "طبقات تكلفة الصنف لا تغطي الكمية المباعة؛ تم إلغاء الفاتورة لحماية دقة التكلفة.");
        }


        /// <summary>
        /// خصم مرتجع الشراء من طبقة التكلفة الأصلية المرتبطة ببند الشراء.
        /// يجب على المستدعي منع التشغيلة المجمدة بالجرد وتحديث رصيدها في نفس المعاملة.
        /// </summary>
        public static void RecordPurchaseReturnCostLayer(
            SQLiteConnection c, SQLiteTransaction t,
            int productId, int batchId, int purchaseInvoiceId,
            int purchaseItemId, int costLayerId, int purchaseReturnId,
            int purchaseReturnItemId, double quantity, string createdAt)
        {
            if (productId <= 0 || batchId <= 0 || purchaseInvoiceId <= 0 ||
                purchaseItemId <= 0 || costLayerId <= 0 ||
                purchaseReturnId <= 0 || purchaseReturnItemId <= 0)
                throw new ArgumentException("بيانات ربط مرتجع الشراء بطبقة التكلفة غير صحيحة.");
            if (double.IsNaN(quantity) || double.IsInfinity(quantity) || quantity <= 0.00000001)
                throw new ArgumentOutOfRangeException("quantity");

            using (var cmd = new SQLiteCommand(@"
SELECT COUNT(*) FROM PurchaseInvoiceItems
WHERE Id=@I AND InvoiceId=@Invoice AND ProductId=@P AND BatchId=@B;", c, t))
            {
                cmd.Parameters.AddWithValue("@I", purchaseItemId);
                cmd.Parameters.AddWithValue("@Invoice", purchaseInvoiceId);
                cmd.Parameters.AddWithValue("@P", productId);
                cmd.Parameters.AddWithValue("@B", batchId);
                if (Convert.ToInt32(cmd.ExecuteScalar()) != 1)
                    throw new InvalidOperationException("بند الشراء الأصلي لا يطابق الفاتورة أو الصنف أو التشغيلة.");
            }

            double cost, original, remaining;
            using (var cmd = new SQLiteCommand(@"
SELECT UnitCost,OriginalQuantity,RemainingQuantity
FROM InventoryCostLayers
WHERE Id=@L AND ProductId=@P AND BatchId=@B
  AND SourceType='Purchase' AND SourceRecordId=@Invoice AND SourceItemId=@Item;", c, t))
            {
                cmd.Parameters.AddWithValue("@L", costLayerId);
                cmd.Parameters.AddWithValue("@P", productId);
                cmd.Parameters.AddWithValue("@B", batchId);
                cmd.Parameters.AddWithValue("@Invoice", purchaseInvoiceId);
                cmd.Parameters.AddWithValue("@Item", purchaseItemId);
                using (var rd = cmd.ExecuteReader())
                {
                    if (!rd.Read()) throw new InvalidOperationException("طبقة تكلفة الشراء الأصلية غير موجودة أو غير مطابقة.");
                    cost = Convert.ToDouble(rd["UnitCost"]);
                    original = Convert.ToDouble(rd["OriginalQuantity"]);
                    remaining = Convert.ToDouble(rd["RemainingQuantity"]);
                    if (rd.Read()) throw new InvalidOperationException("يوجد أكثر من سجل تكلفة مطابق لبند الشراء؛ تم إيقاف المرتجع.");
                }
            }
            if (double.IsNaN(cost) || double.IsInfinity(cost) || cost < 0 ||
                double.IsNaN(original) || double.IsInfinity(original) || original <= 0 ||
                double.IsNaN(remaining) || double.IsInfinity(remaining) ||
                remaining < -0.00000001 || remaining - original > 0.00000001)
                throw new InvalidOperationException("بيانات طبقة تكلفة الشراء الأصلية غير صالحة.");
            if (remaining + 0.00000001 < quantity)
                throw new InvalidOperationException("الكمية المتبقية في طبقة تكلفة الشراء الأصلية لا تكفي؛ قد تكون الكمية بيعت أو سبق إرجاعها.");

            double batchQty, layersQty;
            using (var cmd = new SQLiteCommand(@"
SELECT COALESCE((SELECT Quantity FROM Batches WHERE Id=@B AND ProductId=@P),-1),
       COALESCE((SELECT SUM(RemainingQuantity) FROM InventoryCostLayers WHERE ProductId=@P AND BatchId=@B),0);", c, t))
            {
                cmd.Parameters.AddWithValue("@B", batchId);
                cmd.Parameters.AddWithValue("@P", productId);
                using (var rd = cmd.ExecuteReader())
                {
                    rd.Read();
                    batchQty = Convert.ToDouble(rd[0]);
                    layersQty = Convert.ToDouble(rd[1]);
                }
            }
            if (batchQty < -0.00000001)
                throw new InvalidOperationException("التشغيلة غير موجودة أو لا تخص الصنف.");
            if (Math.Abs(batchQty - layersQty) > 0.00000001)
                throw new InvalidOperationException("طبقات تكلفة التشغيلة غير متطابقة مع رصيدها؛ تم إيقاف المرتجع.");
            if (batchQty + 0.00000001 < quantity)
                throw new InvalidOperationException("رصيد التشغيلة الحالي لا يكفي لكمية المرتجع.");

            using (var cmd = new SQLiteCommand(@"
SELECT COUNT(*) FROM InventoryCostLayerMovements
WHERE MovementType='PurchaseReturn' AND ReferenceTable='PurchaseReturnItems'
AND ReferenceId=@R AND ReferenceItemId=@RI;", c, t))
            {
                cmd.Parameters.AddWithValue("@R", purchaseReturnId);
                cmd.Parameters.AddWithValue("@RI", purchaseReturnItemId);
                if (Convert.ToInt32(cmd.ExecuteScalar()) != 0)
                    throw new InvalidOperationException("تم تسجيل حركة تكلفة بند المرتجع من قبل؛ تم منع تكرار الخصم.");
            }

            string timestamp = string.IsNullOrWhiteSpace(createdAt)
                ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
                : createdAt;
            using (var cmd = new SQLiteCommand(@"
UPDATE InventoryCostLayers
SET RemainingQuantity=CASE WHEN RemainingQuantity-@Q<=0.00000001 THEN 0 ELSE RemainingQuantity-@Q END
WHERE Id=@L AND ProductId=@P AND BatchId=@B AND SourceType='Purchase'
AND SourceRecordId=@Invoice AND SourceItemId=@Item AND RemainingQuantity+0.00000001>=@Q;", c, t))
            {
                cmd.Parameters.AddWithValue("@Q", quantity);
                cmd.Parameters.AddWithValue("@L", costLayerId);
                cmd.Parameters.AddWithValue("@P", productId);
                cmd.Parameters.AddWithValue("@B", batchId);
                cmd.Parameters.AddWithValue("@Invoice", purchaseInvoiceId);
                cmd.Parameters.AddWithValue("@Item", purchaseItemId);
                if (cmd.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("تعذر خصم الكمية من طبقة تكلفة الشراء الأصلية.");
            }
            InsertCostMovement(c, t, costLayerId, productId, "PurchaseReturn", -quantity, cost,
                "PurchaseReturnItems", purchaseReturnId, purchaseReturnItemId,
                "خصم تكلفة مرتجع شراء من طبقة الشراء الأصلية", timestamp);
        }

        private static void InsertCostMovement(
            SQLiteConnection c, SQLiteTransaction t, int layerId, int productId,
            string type, double quantity, double cost, string refTable,
            int? refId, long? refItemId, string notes, string createdAt)
        {
            using (var cmd = new SQLiteCommand(@"
INSERT INTO InventoryCostLayerMovements
(CostLayerId,ProductId,MovementType,QuantityChange,UnitCost,
 ReferenceTable,ReferenceId,ReferenceItemId,Notes,CreatedAt)
VALUES(@L,@P,@T,@Q,@C,@RT,@RI,@RII,@N,@D);", c, t))
            {
                cmd.Parameters.AddWithValue("@L", layerId);
                cmd.Parameters.AddWithValue("@P", productId);
                cmd.Parameters.AddWithValue("@T", type);
                cmd.Parameters.AddWithValue("@Q", quantity);
                cmd.Parameters.AddWithValue("@C", cost);
                cmd.Parameters.AddWithValue("@RT", refTable ?? "");
                cmd.Parameters.AddWithValue("@RI", refId.HasValue ? (object)refId.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("@RII", refItemId.HasValue ? (object)refItemId.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("@N", notes ?? "");
                cmd.Parameters.AddWithValue("@D", createdAt);
                cmd.ExecuteNonQuery();
            }
        }

        private sealed class CostLayerCandidate
        {
            public int Id { get; set; }
            public double UnitCost { get; set; }
            public double RemainingQuantity { get; set; }
        }

    }
}
