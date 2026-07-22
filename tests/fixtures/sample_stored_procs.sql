-- Test fixture: stored procedures with various patterns
-- Used to verify tsql-extractor output

CREATE TABLE dbo.Orders (
    OrderId INT PRIMARY KEY,
    CustomerId INT NOT NULL,
    OrderDate DATETIME,
    TotalAmount DECIMAL(18,2)
);

CREATE TABLE dbo.OrderItems (
    ItemId INT PRIMARY KEY,
    OrderId INT NOT NULL,
    ProductId INT,
    Quantity INT,
    Price DECIMAL(18,2)
);

CREATE TABLE dbo.AuditLog (
    LogId INT IDENTITY PRIMARY KEY,
    Action NVARCHAR(50),
    TableName NVARCHAR(100),
    RecordId INT,
    ChangedAt DATETIME DEFAULT GETDATE()
);

GO

CREATE PROCEDURE dbo.usp_GetOrderDetails
    @OrderId INT,
    @IncludeItems BIT = 1
AS
BEGIN
    SET NOCOUNT ON;

    SELECT o.OrderId, o.CustomerId, o.OrderDate, o.TotalAmount
    FROM dbo.Orders o
    WHERE o.OrderId = @OrderId;

    IF @IncludeItems = 1
    BEGIN
        SELECT i.ItemId, i.ProductId, i.Quantity, i.Price
        FROM dbo.OrderItems i
        WHERE i.OrderId = @OrderId;
    END
END
GO

CREATE PROCEDURE dbo.usp_CreateOrder
    @CustomerId INT,
    @OrderDate DATETIME,
    @NewOrderId INT OUTPUT
AS
BEGIN
    SET NOCOUNT ON;

    INSERT INTO dbo.Orders (CustomerId, OrderDate, TotalAmount)
    VALUES (@CustomerId, @OrderDate, 0);

    SET @NewOrderId = SCOPE_IDENTITY();

    INSERT INTO dbo.AuditLog (Action, TableName, RecordId)
    VALUES ('INSERT', 'Orders', @NewOrderId);
END
GO

CREATE PROCEDURE dbo.usp_UpdateOrderTotal
    @OrderId INT
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Total DECIMAL(18,2);

    SELECT @Total = SUM(Quantity * Price)
    FROM dbo.OrderItems
    WHERE OrderId = @OrderId;

    UPDATE dbo.Orders
    SET TotalAmount = @Total
    WHERE OrderId = @OrderId;
END
GO

CREATE PROCEDURE dbo.usp_DeleteOrder
    @OrderId INT
AS
BEGIN
    SET NOCOUNT ON;

    DELETE FROM dbo.OrderItems WHERE OrderId = @OrderId;
    DELETE FROM dbo.Orders WHERE OrderId = @OrderId;

    INSERT INTO dbo.AuditLog (Action, TableName, RecordId)
    VALUES ('DELETE', 'Orders', @OrderId);
END
GO

CREATE PROCEDURE dbo.usp_ProcessOrders
    @CustomerId INT
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @OrderId INT;
    DECLARE @NewOrderId INT;

    -- Call another procedure
    EXEC dbo.usp_CreateOrder @CustomerId, '2024-01-01', @NewOrderId OUTPUT;

    -- Conditional execution
    IF @NewOrderId IS NOT NULL
    BEGIN
        EXEC dbo.usp_UpdateOrderTotal @NewOrderId;
        EXEC dbo.usp_GetOrderDetails @NewOrderId, 1;
    END

    -- Temp table usage
    CREATE TABLE #TempOrders (OrderId INT, TotalAmount DECIMAL(18,2));

    INSERT INTO #TempOrders (OrderId, TotalAmount)
    SELECT OrderId, TotalAmount
    FROM dbo.Orders
    WHERE CustomerId = @CustomerId;

    -- Dynamic SQL
    DECLARE @sql NVARCHAR(MAX) = N'SELECT * FROM dbo.Orders WHERE CustomerId = ' + CAST(@CustomerId AS NVARCHAR(10));
    EXEC sp_executesql @sql;

    DROP TABLE #TempOrders;
END
GO

-- MERGE example
CREATE PROCEDURE dbo.usp_UpsertOrder
    @OrderId INT,
    @CustomerId INT,
    @TotalAmount DECIMAL(18,2)
AS
BEGIN
    SET NOCOUNT ON;

    MERGE dbo.Orders AS target
    USING (SELECT @OrderId AS OrderId, @CustomerId AS CustomerId, @TotalAmount AS TotalAmount) AS source
    ON target.OrderId = source.OrderId
    WHEN MATCHED THEN
        UPDATE SET TotalAmount = source.TotalAmount
    WHEN NOT MATCHED THEN
        INSERT (OrderId, CustomerId, TotalAmount)
        VALUES (source.OrderId, source.CustomerId, source.TotalAmount);
END
GO
