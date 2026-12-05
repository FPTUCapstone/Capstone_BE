-- Triển khai BE hỗ trợ tên nhóm tiếng Việt TRƯỚC khi đặt @Apply=1.
-- Giữ nguyên ID của tám nhóm chuẩn; chuyển POI từ nhóm bí danh cùng nghĩa nếu có.
-- Không thay tag, sở thích người dùng, giờ, ảnh hoặc dữ liệu lịch sử POI.
-- Lưu các tập kết quả trước khi commit để đối chiếu. Chạy riêng toàn bộ batch.
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @Apply bit=0;
IF DB_NAME()<>N'TripMateDB' THROW 51000,N'Hãy chọn TripMateDB.',1;
IF @@TRANCOUNT<>0 THROW 51001,N'Hãy chạy khi không có giao dịch đang mở.',1;
DECLARE @Names TABLE(english nvarchar(100),vietnamese nvarchar(100),PRIMARY KEY(english));
INSERT @Names VALUES
(N'Beach',N'Bãi biển'),(N'Culture',N'Văn hóa'),(N'Food & Drink',N'Ẩm thực'),
(N'Museum',N'Bảo tàng'),(N'Nature',N'Thiên nhiên'),
(N'Natural attraction',N'Điểm tham quan thiên nhiên'),
(N'Theme park',N'Công viên chủ đề'),(N'Water park',N'Công viên nước');
DROP TABLE IF EXISTS #CategoryRename;
DROP TABLE IF EXISTS #CategoryAlias;
CREATE TABLE #CategoryRename(category_id int PRIMARY KEY,old_name nvarchar(100),new_name nvarchar(100));
CREATE TABLE #CategoryAlias(alias_id int PRIMARY KEY,keep_id int);
DECLARE @PoiAudit TABLE(poi_id bigint,old_category_id int,new_category_id int);
DECLARE @NameAudit TABLE(category_id int,old_name nvarchar(100),new_name nvarchar(100));
DECLARE @Removed TABLE(category_id int,name nvarchar(100));
BEGIN TRY
 BEGIN TRANSACTION;
 -- Nếu Anh và Việt cùng tồn tại, giữ ID nhóm Anh đang dùng làm nhóm chuẩn.
 INSERT #CategoryRename(category_id,old_name,new_name)
 SELECT c.category_id,c.name,n.vietnamese FROM @Names n
 CROSS APPLY(SELECT TOP(1) t.category_id,t.name FROM catalog.POICategories t WITH(UPDLOCK,HOLDLOCK)
 WHERE t.name COLLATE DATABASE_DEFAULT IN(n.english COLLATE DATABASE_DEFAULT,n.vietnamese COLLATE DATABASE_DEFAULT)
 ORDER BY CASE WHEN t.name COLLATE DATABASE_DEFAULT=n.english COLLATE DATABASE_DEFAULT THEN 0 ELSE 1 END,t.category_id)c;
 IF (SELECT COUNT(*) FROM #CategoryRename)<>8
 THROW 51002,N'Thiếu một trong tám nhóm chuẩn; không có thay đổi được ghi.',1;
 INSERT #CategoryAlias(alias_id,keep_id)
 SELECT c.category_id,r.category_id FROM catalog.POICategories c WITH(UPDLOCK,HOLDLOCK)
 JOIN #CategoryRename r ON c.name COLLATE DATABASE_DEFAULT=r.new_name COLLATE DATABASE_DEFAULT
 WHERE c.category_id<>r.category_id;
 SELECT N'NHÓM TRƯỚC CẬP NHẬT' AS ket_qua,c.* FROM catalog.POICategories c
 WHERE c.category_id IN(SELECT category_id FROM #CategoryRename UNION SELECT alias_id FROM #CategoryAlias);
 SELECT N'BÍ DANH SẼ CHUYỂN VỀ NHÓM CHUẨN' AS ket_qua,a.*,c.name FROM #CategoryAlias a
 JOIN catalog.POICategories c ON c.category_id=a.alias_id;
 -- Không tự động xóa dữ liệu ngoài POI nếu schema hiện tại có thêm bảng dùng nhóm bí danh.
 DECLARE @CatTable nvarchar(517),@CatColumn sysname,@CatSql nvarchar(max);
 DECLARE category_refs CURSOR LOCAL FAST_FORWARD FOR
 SELECT DISTINCT QUOTENAME(OBJECT_SCHEMA_NAME(f.parent_object_id))+N'.'+QUOTENAME(OBJECT_NAME(f.parent_object_id)),c.name
 FROM sys.foreign_key_columns f JOIN sys.columns c ON c.object_id=f.parent_object_id AND c.column_id=f.parent_column_id
 WHERE f.referenced_object_id=OBJECT_ID(N'catalog.POICategories') AND f.parent_object_id<>OBJECT_ID(N'catalog.POIs');
 OPEN category_refs;
 FETCH NEXT FROM category_refs INTO @CatTable,@CatColumn;
 WHILE @@FETCH_STATUS=0
 BEGIN
  SET @CatSql=N'IF EXISTS(SELECT 1 FROM '+@CatTable+N' x JOIN #CategoryAlias a ON a.alias_id=x.'+QUOTENAME(@CatColumn)+N') THROW 51003,N''Nhóm bí danh đang được bảng khác sử dụng. Toàn bộ giao dịch được hoàn tác.'',1;';
  EXEC sys.sp_executesql @CatSql;
  FETCH NEXT FROM category_refs INTO @CatTable,@CatColumn;
 END;
 CLOSE category_refs; DEALLOCATE category_refs;
 UPDATE p SET category_id=a.keep_id,updated_at=SYSUTCDATETIME()
 OUTPUT inserted.poi_id,deleted.category_id,inserted.category_id INTO @PoiAudit
 FROM catalog.POIs p JOIN #CategoryAlias a ON a.alias_id=p.category_id;
 DELETE c OUTPUT deleted.category_id,deleted.name INTO @Removed
 FROM catalog.POICategories c JOIN #CategoryAlias a ON a.alias_id=c.category_id;
 UPDATE c SET name=r.new_name
 OUTPUT inserted.category_id,deleted.name,inserted.name INTO @NameAudit
 FROM catalog.POICategories c JOIN #CategoryRename r ON r.category_id=c.category_id
 WHERE c.name COLLATE Latin1_General_100_BIN2<>r.new_name COLLATE Latin1_General_100_BIN2;
 SELECT N'NHÓM ĐÃ ĐỔI TÊN' AS ket_qua,* FROM @NameAudit;
 SELECT N'POI CHUYỂN TỪ BÍ DANH CÙNG NGHĨA' AS ket_qua,* FROM @PoiAudit;
 SELECT N'BÍ DANH ĐÃ GỘP' AS ket_qua,* FROM @Removed;
 SELECT c.category_id,c.name,COUNT_BIG(p.poi_id) AS poi_count FROM catalog.POICategories c
 LEFT JOIN catalog.POIs p ON p.category_id=c.category_id GROUP BY c.category_id,c.name ORDER BY c.category_id;
 IF @Apply=1 BEGIN COMMIT; SELECT N'COMMITTED' AS result; END
 ELSE BEGIN ROLLBACK; SELECT N'PREVIEW_ROLLED_BACK' AS result; END;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;
