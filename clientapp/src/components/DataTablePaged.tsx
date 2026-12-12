import React from 'react';

export interface ColumnDef<T> {
  key: string;
  label: string;
  align?: 'left' | 'right' | 'center';
  render: (row: T, index: number) => React.ReactNode;
}

interface DataTablePagedProps<T> {
  title?: string;
  columns: ColumnDef<T>[];
  items: T[];
  totalCount: number;
  page: number;
  pageSize: number;
  totalPages: number;
  loading?: boolean;
  search?: string;
  onSearchChange?: (q: string) => void;
  searchPlaceholder?: string;
  filters?: React.ReactNode;
  actions?: React.ReactNode;
  onPageChange: (page: number) => void;
  onPageSizeChange: (pageSize: number) => void;
  onRowClick?: (row: T) => void;
  onRowDoubleClick?: (row: T) => void;
  noRowDetail?: boolean;
  emptyText?: string;
  rowKey: (row: T, index: number) => string | number;
}

export function DataTablePaged<T>({
  title,
  columns,
  items,
  totalCount,
  page,
  pageSize,
  totalPages,
  loading,
  search,
  onSearchChange,
  searchPlaceholder = 'Tìm kiếm từ khóa...',
  filters,
  actions,
  onPageChange,
  onPageSizeChange,
  onRowClick,
  onRowDoubleClick,
  noRowDetail,
  emptyText = 'Không có dữ liệu phù hợp.',
  rowKey,
}: DataTablePagedProps<T>) {
  return (
    <div className="card" data-no-row-detail={noRowDetail ? 'true' : undefined}>
      {(title || onSearchChange || filters || actions) && (
        <div className="card-header">
          <div className="row">
            {title && <h3 className="card-title">{title}</h3>}
            {onSearchChange && (
              <input
                type="text"
                className="input"
                style={{ minWidth: 230 }}
                value={search ?? ''}
                onChange={(e) => onSearchChange(e.target.value)}
                placeholder={searchPlaceholder}
              />
            )}
            {filters}
          </div>
          {actions && <div className="row">{actions}</div>}
        </div>
      )}

      <div className="table-wrap" data-no-row-detail={noRowDetail ? 'true' : undefined}>
        <table className="tbl">
          <thead>
            <tr>
              {columns.map((c) => (
                <th key={c.key} className={c.align === 'right' ? 'num' : undefined}>
                  {c.label}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {loading ? (
              <tr>
                <td colSpan={columns.length} style={{ textAlign: 'center', padding: 28, color: '#64748b' }}>
                  Đang tải dữ liệu...
                </td>
              </tr>
            ) : items.length === 0 ? (
              <tr>
                <td colSpan={columns.length} style={{ textAlign: 'center', padding: 28, color: '#64748b' }}>
                  {emptyText}
                </td>
              </tr>
            ) : (
              items.map((row, idx) => (
                <tr
                  key={rowKey(row, idx)}
                  onClick={onRowClick ? () => onRowClick(row) : undefined}
                  onDoubleClick={onRowDoubleClick ? () => onRowDoubleClick(row) : onRowClick ? () => onRowClick(row) : undefined}
                  style={onRowClick || onRowDoubleClick ? { cursor: 'pointer' } : undefined}
                >
                  {columns.map((c) => (
                    <td key={c.key} className={c.align === 'right' ? 'num' : undefined}>
                      {c.render(row, idx)}
                    </td>
                  ))}
                </tr>
              ))
            )}
          </tbody>
        </table>
      </div>

      <div className="pagination-bar">
        <div className="row">
          <span>
            Trang <strong>{page}</strong> / <strong>{totalPages}</strong> · Tổng <strong>{totalCount}</strong> bản ghi
          </span>
        </div>
        <div className="row">
          <span className="muted">Hiển thị:</span>
          <select
            className="select"
            style={{ padding: '4px 8px', fontSize: 12 }}
            value={pageSize}
            onChange={(e) => onPageSizeChange(Number(e.target.value))}
          >
            <option value={15}>15 dòng/trang</option>
            <option value={25}>25 dòng/trang</option>
            <option value={50}>50 dòng/trang</option>
          </select>
          <button
            type="button"
            className="btn gray xs"
            disabled={page <= 1}
            onClick={() => onPageChange(1)}
          >
            « Đầu
          </button>
          <button
            type="button"
            className="btn gray xs"
            disabled={page <= 1}
            onClick={() => onPageChange(page - 1)}
          >
            ‹ Trước
          </button>
          <button
            type="button"
            className="btn gray xs"
            disabled={page >= totalPages}
            onClick={() => onPageChange(page + 1)}
          >
            Sau ›
          </button>
          <button
            type="button"
            className="btn gray xs"
            disabled={page >= totalPages}
            onClick={() => onPageChange(totalPages)}
          >
            Cuối »
          </button>
        </div>
      </div>
    </div>
  );
}
