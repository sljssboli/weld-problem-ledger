import React, { useEffect, useMemo, useRef, useState, useCallback } from 'react';
import { AgGridReact } from 'ag-grid-react';
import { ModuleRegistry, AllCommunityModule } from 'ag-grid-community';
import type { ColDef, GridApi, GridReadyEvent, ICellRendererParams, CellValueChangedEvent, RowSelectedEvent } from 'ag-grid-community';
import { api, fmtLocal, statusLabel, sourceLabel, ApiError, buildQuery } from '../api';
import type { Line, MasterData, ProbeInfo, RecordFilter, RecordList, RecordRow, Station, Shift, AuditItem, Device, UpdateStatus } from '../types';
import { Modal, ConfirmDialog, Badge, useToast, errMsg } from './common';
import { RecordDrawer } from './RecordDrawer';
import { RecordEditorModal } from './RecordEditorModal';
import { RecordsExport } from './RecordsExport';
import { MasterDataModal } from './MasterDataModal';
import { AuditModal } from './AuditModal';
import { ReclassifyModal } from './ReclassifyModal';
import { PhoneExportImport } from './PhoneExportImport';
import { TextLedgerImport } from './TextLedgerImport';

ModuleRegistry.registerModules([AllCommunityModule]);

export function RibbonButton({ icon, label, onClick, disabled, primary, danger, title }: {
  icon?: string; label: string; onClick: () => void; disabled?: boolean; primary?: boolean; danger?: boolean; title?: string;
}) {
  return (
    <button className={`rbtn ${primary ? 'primary' : ''} ${danger ? 'danger' : ''}`} onClick={onClick} disabled={disabled} title={title}>
      {icon && <span aria-hidden>{icon}</span>}
      <span>{label}</span>
    </button>
  );
}

export type ActiveTab = 'ledger' | 'report' | 'ai';

type PortCheckResult = {
  ok: boolean; lan_port: number; local_port: number; listening: boolean; firewall_enabled: boolean; firewall_allows: boolean;
  current_profiles: string; matched_rules: string[]; is_admin: boolean; summary: string; detail: string; tips: string[];
};

export function Workbench({ onLogout, serverName }: { onLogout: () => void; serverName: string }) {
  const toast = useToast();
  const [activeTab, setActiveTab] = useState<ActiveTab>('ledger');
  const [master, setMaster] = useState<MasterData | null>(null);
  const [probe, setProbe] = useState<ProbeInfo | null>(null);
  const [devices, setDevices] = useState<Device[]>([]);
  const [filter, setFilter] = useState<RecordFilter>({ page: 1, page_size: 500, sort_by: 'occurred_start', sort_dir: 'desc' });
  const [allRows, setAllRows] = useState<RecordRow[]>([]);
  const [loading, setLoading] = useState(false);
  const [selected, setSelected] = useState<RecordRow | null>(null);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [editingCell, setEditingCell] = useState<{ row: RecordRow; field: string; value: string } | null>(null);
  const [dirty, setDirty] = useState<Record<string, Partial<RecordRow>>>({});
  const [undoStack, setUndoStack] = useState<Record<string, Partial<RecordRow>> | null>(null);
  const [showEditor, setShowEditor] = useState<'new' | RecordRow | null>(null);
  const [confirmDelete, setConfirmDelete] = useState<RecordRow | null>(null);
  const [deleteReason, setDeleteReason] = useState('');
  const [reclassify, setReclassify] = useState<RecordRow | null>(null);
  const [showMaster, setShowMaster] = useState(false);
  const [showAudit, setShowAudit] = useState(false);
  const [showExport, setShowExport] = useState(false);
const [showPhoneImport, setShowPhoneImport] = useState(false);
  const [showTextImport, setShowTextImport] = useState(false);
  const [showDataDir, setShowDataDir] = useState(false);
  const [update, setUpdate] = useState<UpdateStatus | null>(null);
  const [updateChecking, setUpdateChecking] = useState(false);
  const [showUpdateNotes, setShowUpdateNotes] = useState(false);
  const [dismissedUpdate, setDismissedUpdate] = useState<string>(() => {
    try { return localStorage.getItem('pl_update_dismissed') ?? ''; } catch { return ''; }
  });
  const checkUpdate = useCallback(async () => {
    setUpdateChecking(true);
    try {
      const r = await api.post<UpdateStatus>('/api/admin/update/check');
      setUpdate(r);
      if (r.has_update) {
        setDismissedUpdate('');
        try { localStorage.removeItem('pl_update_dismissed'); } catch { /* ignore */ }
        setShowUpdateNotes(true);
      } else if (r.error) {
        toast.push(`检查更新失败：${r.error}`, 'warn');
      } else {
        toast.push('当前已是最新版本', 'success');
      }
    } catch (e) {
      toast.push(errMsg(e), 'error');
    } finally {
      setUpdateChecking(false);
    }
  }, [toast]);
  const dismissUpdate = (version: string) => {
    setDismissedUpdate(version);
    try { localStorage.setItem('pl_update_dismissed', version); } catch { /* ignore */ }
  };
  useEffect(() => {
    api.get<UpdateStatus>('/api/admin/update').then(setUpdate).catch(() => { /* 更新检查失败不影响工作台 */ });
  }, []);
  const [portCheck, setPortCheck] = useState<PortCheckResult | null>(null);
  const [showPortCheck, setShowPortCheck] = useState(false);
  const [portCheckMsg, setPortCheckMsg] = useState<string | null>(null);
  const [firewallBusy, setFirewallBusy] = useState(false);
  const [showPair, setShowPair] = useState(false);
  const [pairCode, setPairCode] = useState<{ code: string; expires_at: string } | null>(null);
  const [pairLoading, setPairLoading] = useState(false);
  const [leftCollapsed, setLeftCollapsed] = useState(false);
  const [rightCollapsed, setRightCollapsed] = useState(false);
  const [narrow, setNarrow] = useState(false);
  useEffect(() => {
    const mq = window.matchMedia('(max-width: 1500px)');
    const update = () => setNarrow(mq.matches);
    update();
    mq.addEventListener('change', update);
    return () => mq.removeEventListener('change', update);
  }, []);
  // 窄窗口下工作区改为单列，主台账占满剩余宽度
  const effLeftCollapsed = narrow ? true : leftCollapsed;
  const effRightCollapsed = narrow ? true : rightCollapsed;
  // 窄屏下筛选面板在左侧抽屉里：先打开抽屉再聚焦关键词输入框；宽屏下若左栏收起则展开后聚焦
  const focusFilter = useCallback(() => {
    if (narrow) {
      setShowNarrowLeft(true);
      window.setTimeout(() => document.getElementById('narrow-filter-keyword')?.focus(), 50);
      return;
    }
    if (effLeftCollapsed) setLeftCollapsed(false);
    window.setTimeout(() => document.getElementById('filter-keyword')?.focus(), 50);
  }, [narrow, effLeftCollapsed]);
  const [showNarrowLeft, setShowNarrowLeft] = useState(false);
  const [showNarrowRight, setShowNarrowRight] = useState(false);
  const [sheetLineId, setSheetLineId] = useState<string>('');
  const [photoView, setPhotoView] = useState<RecordRow | null>(null);
  const gridApiRef = useRef<GridApi<RecordRow> | null>(null);
  const filterRef = useRef(filter);
  filterRef.current = filter;

  const showToastError = useCallback((e: unknown) => {
    if (e instanceof ApiError) {
      toast.push(`${e.message}（${e.code}）`, 'error');
    } else {
      toast.push(errMsg(e), 'error');
    }
  }, [toast]);

  const loadMaster = useCallback(async () => {
    try {
      setMaster(await api.get<MasterData>('/api/admin/master-data'));
    } catch (e) { showToastError(e); }
  }, [showToastError]);

  const loadProbe = useCallback(async () => {
    try {
      const p = await api.get<ProbeInfo>('/api/admin/probe');
      setProbe(p);
      setDevices(p.devices);
    } catch { /* 探针轮询失败不打断 */ }
  }, []);

  const runPortCheck = useCallback(async () => {
    try {
      const r = await api.post<PortCheckResult>('/api/admin/probe/port-check', {});
      setPortCheck(r); setPortCheckMsg(null); setShowPortCheck(true);
      loadProbe();
    } catch (e) { showToastError(e); }
  }, [loadProbe, showToastError]);

  const allowLanPort = useCallback(async () => {
    setFirewallBusy(true);
    setPortCheckMsg(null);
    try {
      const r = await api.post<{ ok: boolean; changed: boolean; cancelled: boolean; message: string; check: PortCheckResult }>('/api/admin/probe/firewall-allow', {});
      setPortCheck(r.check);
      setPortCheckMsg(r.message);
      toast.push(r.ok ? '防火墙已放行入站端口' : r.message, r.ok ? 'success' : 'error');
      loadProbe();
    } catch (e) { showToastError(e); } finally { setFirewallBusy(false); }
  }, [loadProbe, showToastError, toast]);

  const rows = useMemo(() => {
    const effLine = sheetLineId || filter.line_id || '';
    return allRows.map((r) => {
      const patch = dirty[r.id];
      const merged = patch ? { ...r, ...patch } : r;
      if (effLine && merged.lineId !== effLine) return null;
      return merged;
    }).filter((x): x is RecordRow => x !== null);
  }, [allRows, dirty, sheetLineId, filter.line_id]);

  const loadRecords = useCallback(async (f: RecordFilter = filterRef.current) => {
    setLoading(true);
    try {
      const query: Record<string, unknown> = { ...f };
      if (query.include_deleted === false) delete query.include_deleted;
      const res = await api.get<RecordList>(`/api/admin/records${buildQuery(query)}`);
      setAllRows(res.items);
    } catch (e) {
      showToastError(e);
    } finally {
      setLoading(false);
    }
  }, [showToastError]);

  useEffect(() => {
    loadMaster();
    loadProbe();
    loadRecords(filter);
    const timer = window.setInterval(loadProbe, 5000);
    return () => window.clearInterval(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const applyFilter = useCallback((next: RecordFilter, opts?: { keepSheet?: boolean }) => {
    const merged: RecordFilter = { ...next, page: 1, page_size: 500, sort_by: next.sort_by ?? 'occurred_start', sort_dir: next.sort_dir ?? 'desc' };
    setFilter(merged);
    if (!opts?.keepSheet) setSheetLineId('');
    loadRecords(merged);
  }, [loadRecords]);

  const refresh = useCallback(() => {
    setDirty({});
    loadRecords(filterRef.current);
    loadProbe();
    loadMaster();
  }, [loadRecords, loadProbe, loadMaster]);

  const gridApi = gridApiRef.current;

  const onGridReady = (e: GridReadyEvent<RecordRow>) => {
    gridApiRef.current = e.api;
  };

  const selectRow = useCallback((row: RecordRow | null) => {
    setSelected(row);
    if (!row) { setDrawerOpen(false); return; }
    // 从最新 allRows 取数据
    const latest = allRows.find((x) => x.id === row.id) ?? row;
    setSelected(latest);
    setDrawerOpen(true);
    setEditingCell(null);
  }, [allRows]);

  const useMemoLatestSelected = () => {
    if (!selected) return null;
    return allRows.find((x) => x.id === selected.id) ?? selected;
  };

  // 单元格编辑
  const saveCell = useCallback(async (row: RecordRow, field: string, value: string) => {
    const patch: Partial<RecordRow> = { [field]: value as never };
    // 本地脏数据记录
    const base = allRows.find((x) => x.id === row.id) ?? row;
    const eff: RecordRow = { ...base, ...(dirty[row.id] ?? {}), ...patch };
    try {
      const body = toRecordBody(eff);
      const updated = await api.put<RecordRow>(`/api/admin/records/${row.id}`, body);
      setAllRows((prev) => prev.map((x) => (x.id === row.id ? { ...updated, photos: updated.photos ?? x.photos } : x)));
      setDirty((prev) => { const copy = { ...prev }; delete copy[row.id]; return copy; });
      setSelected((cur) => (cur && cur.id === row.id ? { ...updated, photos: updated.photos ?? cur.photos } : cur));
      toast.push('已保存', 'success');
      loadProbe();
    } catch (e) {
      if (e instanceof ApiError && e.code === 'VERSION_CONFLICT') {
        const server = (e.details?.server_record ?? null) as RecordRow | null;
        toast.push(`版本冲突：服务端版本 v${e.details?.current_version ?? '?'}，请刷新后重试或比较差异。`, 'error');
        if (server) {
          setEditingCell(null);
          setDrawerOpen(true);
          setSelected(server);
        }
      } else {
        setDirty((prev) => ({ ...prev, [row.id]: { ...(prev[row.id] ?? {}), ...patch } }));
        showToastError(e);
      }
    }
  }, [allRows, dirty, toast, showToastError, loadProbe]);

  const cellValueChanged = (e: CellValueChangedEvent<RecordRow>) => {
    const row = e.data;
    const field = e.colDef.field;
    if (!row || !field) return;
    if (field === 'lineId' || field === 'stationId') {
      // 线体/工位选择在详情抽屉中处理，避免在表格内直接改 ID
      e.node.setDataValue(field, (e.oldValue as string) ?? row[field as keyof RecordRow]);
      return;
    }
    setDirty((prev) => ({ ...prev, [row.id]: { ...(prev[row.id] ?? {}), [field]: e.newValue } }));
  };

  const toRecordBody = (r: RecordRow, opts?: { conflictResolved?: boolean; adminReason?: string }) => ({
    id: r.id,
    expected_version: r.version,
    line_id: r.lineId,
    station_id: (r.stationName || r.stationNameSnapshot || r.stationId || '').trim(),
    ownership_id: r.ownershipId ?? '',
    problem: r.problem,
    analysis: r.analysis,
    resolution: r.resolution,
    occurred_start: r.occurredStart,
    occurred_end: r.occurredEnd,
    status: r.status,
    operator_label: r.operatorLabel,
    photos: (r.photos ?? []).filter((p) => !p.deletedAt).map((p) => ({ photo_id: p.id, sha256: p.sha256, captured_at: p.capturedAt, source: p.source })),
    conflict_resolved: opts?.conflictResolved === true ? true : undefined,
    admin_reason: opts?.adminReason
  });

  const saveSelected = useCallback(async (opts?: { conflictResolved?: boolean }) => {
    if (!selected) return;
    const base = allRows.find((x) => x.id === selected.id) ?? selected;
    const eff: RecordRow = { ...base, ...(dirty[selected.id] ?? {}) };
    if (!((eff.stationName || eff.stationNameSnapshot || eff.stationId || '').trim())) {
      toast.push('请填写工位后再保存', 'error');
      return;
    }
    const ownershipOptions = (master?.ownership_options ?? []).filter((o) => o.active);
    // 把已有归属清空时必须重选；历史记录原本就没有归属（空）时，改状态等其他字段不强制补选
    if (ownershipOptions.length > 0 && !eff.ownershipId && base.ownershipId) {
      toast.push('请选择问题归属后再保存', 'error');
      return;
    }
    try {
      const body = toRecordBody(eff, { conflictResolved: opts?.conflictResolved, adminReason: opts?.conflictResolved ? '冲突解决：保留 PC 版本' : 'PC 端人工修改' });
      const updated = await api.put<RecordRow>(`/api/admin/records/${selected.id}`, body);
      setAllRows((prev) => prev.map((x) => (x.id === selected.id ? { ...updated, photos: updated.photos ?? x.photos } : x)));
      setDirty((prev) => { const copy = { ...prev }; delete copy[selected.id]; return copy; });
      setSelected({ ...updated, photos: updated.photos ?? base.photos });
      toast.push('已保存', 'success');
      loadProbe();
    } catch (e) {
      if (e instanceof ApiError && e.code === 'VERSION_CONFLICT' && !opts?.conflictResolved) {
        const server = (e.details?.server_record ?? null) as RecordRow | null;
        const cur = (e.details?.current_version ?? '?') as string;
        const ok = window.confirm(`版本冲突：服务端版本为 v${cur}（本地 v${eff.version}）。\n\n确定 = 用本地修改覆盖服务端（保留手机/服务端已有照片并写审计）\n取消 = 稍后处理（刷新页面查看最新数据）`);
        if (ok) {
          // 以服务端当前版本为基准重试
          setSelected((prevSel) => (prevSel ? { ...eff, version: Number(e.details?.current_version ?? eff.version) } : prevSel));
          const retryBody = { ...toRecordBody({ ...eff, version: Number(e.details?.current_version ?? eff.version) }), expected_version: Number(e.details?.current_version ?? eff.version), conflict_resolved: true, admin_reason: '冲突解决：保留 PC 版本' };
          try {
            const updated = await api.put<RecordRow>(`/api/admin/records/${selected.id}`, retryBody);
            setAllRows((prev) => prev.map((x) => (x.id === selected.id ? { ...updated, photos: updated.photos ?? x.photos } : x)));
            setDirty((prev) => { const copy = { ...prev }; delete copy[selected.id]; return copy; });
            setSelected({ ...updated, photos: updated.photos ?? base.photos });
            toast.push('已按冲突解决保存', 'success');
            loadProbe();
          } catch (e2) { showToastError(e2); }
        } else if (server) {
          setSelected(server);
        }
      } else {
        showToastError(e);
      }
    }
  }, [selected, allRows, dirty, toast, showToastError, loadProbe, master]);

  const hasDirtySelected = selected ? !!dirty[selected.id] || Object.keys(dirty).length > 0 : Object.keys(dirty).length > 0;

  const deleteSelected = () => {
    if (!selected) return;
    setDeleteReason('');
    setConfirmDelete(selected);
  };

  const doDelete = async () => {
    if (!confirmDelete) return;
    try {
      const updated = await api.del<RecordRow>(`/api/admin/records/${confirmDelete.id}`, { reason: deleteReason || '管理员删除' });
      if (filter.include_deleted) {
        setAllRows((prev) => prev.map((x) => (x.id === confirmDelete.id ? { ...updated, photos: updated.photos ?? x.photos } : x)));
        setSelected({ ...updated, photos: updated.photos ?? confirmDelete.photos });
      } else {
        // 未勾选“显示已删除”时，删除后该记录不再属于当前列表：直接移出并清除选中
        setAllRows((prev) => prev.filter((x) => x.id !== confirmDelete.id));
        setSelected((cur) => (cur && cur.id === confirmDelete.id ? null : cur));
        setDrawerOpen(false);
      }
      setConfirmDelete(null);
      toast.push('已删除（勾选“显示已删除”可恢复）', 'success');
      loadProbe();
    } catch (e) { showToastError(e); }
  };

  const restoreSelected = async () => {
    if (!selected) return;
    try {
      const updated = await api.post<RecordRow>(`/api/admin/records/${selected.id}/restore`, { reason: '管理员恢复' });
      setAllRows((prev) => (filter.include_deleted ? prev.map((x) => (x.id === updated.id ? { ...updated, photos: updated.photos ?? x.photos } : x)) : prev.filter((x) => x.id !== updated.id)));
      setSelected({ ...updated, photos: updated.photos ?? selected.photos });
      toast.push('已恢复', 'success');
      loadProbe();
    } catch (e) { showToastError(e); }
  };

  const undo = () => {
    if (Object.keys(dirty).length === 0) return;
    setUndoStack(dirty);
    setDirty({});
    toast.push('已撤销未保存的修改', 'info');
  };

  const columnDefs = useMemo<ColDef<RecordRow>[]>(() => [
    {
      headerName: '发生开始时间', field: 'occurredStart', width: 150, pinned: 'left', sortable: true,
      valueFormatter: (p) => fmtLocal(p.value as string),
      cellRenderer: (p: ICellRendererParams<RecordRow>) => (
        <span title={p.data?.occurredStart}><span className={p.data?.deletedAt ? 'muted' : ''}>{fmtLocal(p.data?.occurredStart)}</span></span>
      )
    },
    {
      headerName: '线体', field: 'lineNameSnapshot', width: 92, pinned: 'left', sortable: true,
      valueGetter: (p) => p.data?.lineName ?? p.data?.lineNameSnapshot ?? p.data?.lineId ?? ''
    },
    {
      headerName: '工位', field: 'stationNameSnapshot', width: 116, pinned: 'left', sortable: true,
      valueGetter: (p) => p.data?.stationName ?? p.data?.stationNameSnapshot ?? p.data?.stationId ?? ''
    },
    {
      headerName: '问题归属', field: 'ownershipName', width: 100, pinned: 'left', sortable: true,
      valueGetter: (p) => p.data?.ownershipName ?? (master?.ownership_options ?? []).find((o) => o.id === p.data?.ownershipId)?.name
        ?? (p.data?.ownershipId ? '原归属（已停用/删除）' : '')
    },
    {
      headerName: '问题摘要', field: 'problem', width: 300, flex: 1, minWidth: 180, wrapText: true, autoHeight: false,
      cellRenderer: (p: ICellRendererParams<RecordRow>) => (
        <div className="cell-2line" title={p.data?.problem}>{p.data?.problem}</div>
      )
    },
    {
      headerName: '发生结束时间', field: 'occurredEnd', width: 150,
      cellRenderer: (p: ICellRendererParams<RecordRow>) => <span>{p.data?.occurredEnd ? fmtLocal(p.data.occurredEnd) : <span className="muted">—</span>}</span>
    },
    {
      headerName: '状态', field: 'status', width: 92, editable: true,
      cellEditor: 'agSelectCellEditor', cellEditorParams: { values: ['open', 'closed'] },
      cellRenderer: (p: ICellRendererParams<RecordRow>) => (
        p.data ? <Badge kind={p.data.status === 'closed' ? 'closed' : 'open'}>{statusLabel(p.data.status)}</Badge> : null
      )
    },
    {
      headerName: '同步来源', field: 'source', width: 88,
      valueFormatter: (p) => sourceLabel(p.value as string)
    },
    { headerName: '记录人', field: 'operatorLabel', width: 142 },
    {
      headerName: '照片', field: 'photoCount', width: 60, sortable: false,
      cellRenderer: (p: ICellRendererParams<RecordRow>) => (
        <span className="link" onClick={() => setPhotoView(allRows.find((x) => x.id === p.data?.id) ?? p.data ?? null)}>{p.data?.photoCount ?? 0}</span>
      )
    },
    {
      headerName: '最近修改', field: 'updatedAtServer', width: 150,
      valueFormatter: (p) => fmtLocal(p.value as string)
    },
    {
      headerName: '版本', field: 'version', width: 110,
      cellRenderer: (p: ICellRendererParams<RecordRow>) => (
        <span>
          v{p.data?.version}
          {p.data?.deletedAt ? <> <Badge kind="deleted">已删除</Badge></> : null}
          {p.data?.classificationOverridden ? <> <Badge kind="blue">重新归类</Badge></> : null}
        </span>
      )
    }
  ], [allRows, master]);

  const defaultColDef = useMemo<ColDef>(() => ({
    sortable: true,
    resizable: true,
    suppressHeaderMenuButton: true
  }), []);

  const selectedLatest = useMemoLatestSelected();

  const showRowDetail = (row: RecordRow) => {
    setSelected(row);
    setDrawerOpen(true);
  };

  const openNew = () => setShowEditor('new');

  const refreshRow = (row: RecordRow) => {
    setAllRows((prev) => prev.map((x) => (x.id === row.id ? row : x)));
    setSelected(row);
  };

  return (
    <div className="app-shell">
      <div className="titlebar">
        <span className="brand">焊装问题台账</span>
        <span className="meta">数据日期：{new Date().toLocaleDateString('zh-CN')}</span>
        <span className="meta">服务：{serverName}</span>
        <span className="spacer" />
        <span className="meta">管理员</span>
        <button onClick={onLogout}>退出</button>
      </div>

      <div className="tabs-row">
        <button className={`tab ${activeTab === 'ledger' ? 'active' : ''}`} onClick={() => setActiveTab('ledger')}>台账</button>
        <button className={`tab ${activeTab === 'report' ? 'active' : ''}`} onClick={() => setActiveTab('report')}>报表</button>
        <button className={`tab ${activeTab === 'ai' ? 'active' : ''}`} onClick={() => setActiveTab('ai')}>AI 分析</button>
        <button className={`tab`} onClick={() => { setShowMaster(true); }}>主数据配置</button>
        <button className={`tab`} onClick={() => setShowAudit(true)}>审计记录</button>
        <button className={`tab`} onClick={() => setShowDataDir(true)}>数据目录</button>
        <span className="spacer" />
        <button className={`tab`} onClick={() => { setShowPair(true); setPairCode(null); }}>生成配对码</button>
        <button className={`tab`} onClick={checkUpdate} disabled={updateChecking} title="检查 GitHub 上是否有新版本">
          {updateChecking ? '检查更新中…' : '检查更新'}
        </button>
      </div>

      {update?.has_update && update.latest_version && update.latest_version !== dismissedUpdate && (
        <div className="update-banner">
          <span>🆕 发现新版本 <b>v{update.latest_version}</b>（当前 v{update.current_version}）</span>
          <button className="link-btn" onClick={() => setShowUpdateNotes(true)}>查看更新说明</button>
          {update.download_url && <a href={update.download_url} target="_blank" rel="noreferrer">下载更新</a>}
          <span className="spacer" />
          <button className="link-btn" onClick={() => dismissUpdate(update.latest_version!)}>忽略此版本</button>
        </div>
      )}

      {activeTab === 'ledger' && (
        <>
          <div className="ribbon">
            <div className="ribbon-group">
              <div className="group-buttons">
                <RibbonButton icon="＋" label="新增" onClick={openNew} primary />
                <RibbonButton icon="💾" label="保存" onClick={() => saveSelected()} disabled={!selected || !hasDirtySelected} title="保存当前选中行的修改" />
                <RibbonButton icon="↶" label="撤销修改" onClick={undo} disabled={Object.keys(dirty).length === 0} />
                {selected && selected.deletedAt
                  ? <RibbonButton icon="♻" label="恢复" onClick={restoreSelected} />
                  : <RibbonButton icon="🗑" label="删除" onClick={deleteSelected} disabled={!selected} danger />}
              </div>
              <div className="group-label">开始</div>
            </div>
            <div className="ribbon-group">
              <div className="group-buttons">
                <RibbonButton icon="🔍" label="筛选" onClick={focusFilter} />
                <RibbonButton icon="⟳" label="刷新" onClick={refresh} />
                <RibbonButton icon="🧭" label="重新归类" onClick={() => selected && setReclassify(selected)} disabled={!selected} title="管理员人工更正业务日期/班次" />
                <RibbonButton icon="📜" label="审计记录" onClick={() => setShowAudit(true)} />
                <RibbonButton icon="🧰" label="主数据" onClick={() => setShowMaster(true)} />
                <RibbonButton icon="📥" label="导入手机台账" onClick={() => setShowPhoneImport(true)} title="导入手机端「导出本机台账」zip（微信/飞书传来），识别并导入未上传的故障记录" />
                <RibbonButton icon="📝" label="文本补录" onClick={() => setShowTextImport(true)} title="服务端预设工作流：粘贴现场文本式故障简报，解析预览后确认补录到台账" />
                <label className="small gap8" style={{ marginLeft: 4 }}>
                  <input type="checkbox" checked={!!filter.include_deleted} onChange={(e) => applyFilter({ ...filter, include_deleted: e.target.checked })} />
                  显示已删除
                </label>
              </div>
              <div className="group-label">数据</div>
            </div>
            <div className="ribbon-group">
              <div className="group-buttons">
                <RibbonButton icon="📊" label="导出 Excel" onClick={() => setShowExport(true)} />
              </div>
              <div className="group-label">报表</div>
            </div>
            <div className="ribbon-group">
              <div className="group-buttons">
                <RibbonButton icon="🤖" label="AI 分析" onClick={() => setActiveTab('ai')} />
              </div>
              <div className="group-label">AI</div>
            </div>
            <div className="ribbon-group">
              <div className="group-buttons">
                <RibbonButton icon="🔑" label={pairCode ? `配对码 ${pairCode.code}` : '生成配对码'} onClick={() => { setShowPair(true); }} />
                <RibbonButton icon="📱" label="设备列表" onClick={() => { setShowPair(true); }} />
              </div>
              <div className="group-label">设备与服务器</div>
            </div>
          </div>

          <div className="workspace">
            <div className={`workspace-inner ${effLeftCollapsed ? 'collapsed-left' : ''} ${effRightCollapsed ? 'collapsed-right' : ''}`}>
              {effLeftCollapsed ? (
                narrow ? <div className="narrow-drawer-btn" title="工作表 / 筛选" onClick={() => setShowNarrowLeft(true)}>▸<span>工作表/筛选</span></div> : <div className="pane"><div className="collapse-bar" onClick={() => setLeftCollapsed(false)}>▸ 工作表 / 筛选</div></div>
              ) : (
                <div className="pane">
                  <div className="pane-header"><span className="grow">工作表 / 筛选</span><button className="close-x" title="收起" onClick={() => setLeftCollapsed(true)}>◂</button></div>
                  <div className="pane-body">
                    <div className="side-section">
                      <h4>工作表</h4>
                      <ul className="sheet-list">
                        <li className={!sheetLineId ? 'active' : ''} onClick={() => { setSheetLineId(''); }}>
                          <span>总台账</span><span className="count">{allRows.length}</span>
                        </li>
                        {(master?.lines ?? []).map((l) => (
                          <li key={l.id} className={sheetLineId === l.id ? 'active' : ''} onClick={() => setSheetLineId(l.id)}>
                            <span>{l.name}</span><span className="count">{allRows.filter((r) => r.lineId === l.id).length}</span>
                          </li>
                        ))}
                      </ul>
                    </div>
                    <div className="side-section">
                      <h4>快捷筛选</h4>
                      <div className="filter-row">
                        <label htmlFor="filter-keyword">关键词</label>
                        <input id="filter-keyword" type="text" placeholder="问题 / 分析 / 记录人" defaultValue={filter.keyword ?? ''}
                          onKeyDown={(e) => { if (e.key === 'Enter') applyFilter({ ...filter, keyword: (e.target as HTMLInputElement).value }); }}
                          onBlur={(e) => { if (e.target.value !== (filter.keyword ?? '')) applyFilter({ ...filter, keyword: e.target.value }); }} />
                      </div>
                      <div className="filter-row">
                        <label>业务日期从</label>
                        <input type="date" value={filter.date_from ?? ''} onChange={(e) => applyFilter({ ...filter, date_from: e.target.value })} />
                      </div>
                      <div className="filter-row">
                        <label>业务日期到</label>
                        <input type="date" value={filter.date_to ?? ''} onChange={(e) => applyFilter({ ...filter, date_to: e.target.value })} />
                      </div>
                      <div className="filter-row">
                        <label>班次</label>
                        <select value={filter.shift_id ?? ''} onChange={(e) => applyFilter({ ...filter, shift_id: e.target.value })}>
                          <option value="">全部班次</option>
                          {(master?.shifts ?? []).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
                        </select>
                      </div>
                      <div className="filter-row">
                        <label>状态</label>
                        <select value={filter.status ?? ''} onChange={(e) => applyFilter({ ...filter, status: e.target.value })}>
                          <option value="">全部</option>
                          <option value="open">进行中</option>
                          <option value="closed">已完成</option>
                        </select>
                      </div>
                      <div className="filter-row">
                        <label>线体</label>
                        <select value={filter.line_id ?? ''} onChange={(e) => applyFilter({ ...filter, line_id: e.target.value }, { keepSheet: true })}>
                          <option value="">全部线体</option>
                          {(master?.lines ?? []).map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
                        </select>
                      </div>
                      <div className="filter-row">
                        <label htmlFor="filter-station">工位</label>
                        <input id="filter-station" key={`filter-station-${filter.station ?? ''}`} type="text" placeholder="输入工位（模糊匹配）" defaultValue={filter.station ?? ''}
                          onKeyDown={(e) => { if (e.key === 'Enter') applyFilter({ ...filter, station: (e.target as HTMLInputElement).value.trim() }); }}
                          onBlur={(e) => { if (e.target.value.trim() !== (filter.station ?? '')) applyFilter({ ...filter, station: e.target.value.trim() }); }} />
                      </div>
                      <button className="rbtn" style={{ width: '100%', justifyContent: 'center' }} onClick={() => applyFilter({ page: 1, page_size: 500, sort_by: 'occurred_start', sort_dir: 'desc' })}>
                        清空筛选
                      </button>
                    </div>
                  </div>
                </div>
              )}

              <div className="pane center-pane">
                <div className="pane-header">
                  <span className="grow">{sheetLineId ? (master?.lines.find((l) => l.id === sheetLineId)?.name ?? '线体') : '主台账'}</span>
                  <span className="small muted">已筛选 {rows.length} 条{loading ? ' · 加载中…' : ''}</span>
                </div>
                <div className="grid-wrap ag-theme-quartz" style={{ height: '100%' }}>
                  <AgGridReact<RecordRow>
                    rowData={rows}
                    columnDefs={columnDefs}
                    defaultColDef={defaultColDef}
                    rowHeight={38}
                    headerHeight={34}
                    getRowId={(p) => p.data.id}
                    animateRows={false}
                    singleClickEdit={false}
                    stopEditingWhenCellsLoseFocus={true}
                    onGridReady={onGridReady}
                    onRowClicked={(e) => { if (e.data) selectRow(e.data); }}
                    onCellDoubleClicked={(e) => {
                      if (e.data && (e.colDef.field === 'status')) { gridApi?.startEditingCell({ rowIndex: e.rowIndex!, colKey: e.column!.getColId() }); }
                      else if (e.data) { showRowDetail(e.data); }
                    }}
                    onCellValueChanged={cellValueChanged}
                    rowSelection={{ mode: 'singleRow', enableClickSelection: true, checkboxes: false }}
                    onRowSelected={(e: RowSelectedEvent<RecordRow>) => { if (e.node.isSelected() && e.data) setSelected(allRows.find((x) => x.id === e.data!.id) ?? e.data); }}
                    getRowClass={(p) => (p.data?.deletedAt ? 'row-deleted' : '')}
                    overlayNoRowsTemplate="当前筛选下没有记录，请点击上方“新增”或调整筛选条件"
                  />
                </div>
                <div className="cell-bar">
                  <div className="cell-addr">
                    {selectedLatest ? `已选：${selectedLatest.lineName ?? selectedLatest.lineNameSnapshot ?? ''} ${selectedLatest.stationName ?? selectedLatest.stationNameSnapshot ?? ''}（v${selectedLatest.version}）` : '单击选中一行，双击编辑或打开详情'}
                  </div>
                  <div><span className="muted small">单元格编辑栏：在右侧详情抽屉中编辑完整字段；双击“状态”单元格可直接切换。Esc 关闭抽屉。</span></div>
                  <div className="cell-actions">
                    <button className="rbtn" disabled={!selectedLatest} onClick={() => selectedLatest && setDrawerOpen((v) => !v)}>{drawerOpen ? '收起详情' : '展开详情'}</button>
                  </div>
                </div>
                {drawerOpen && selectedLatest && (
                  <RecordDrawer
                    row={dirty[selectedLatest.id] ? { ...selectedLatest, ...dirty[selectedLatest.id] } : selectedLatest}
                    master={master}
                    dirty={!!dirty[selectedLatest.id]}
                    onChange={(patch) => setDirty((prev) => ({ ...prev, [selectedLatest.id]: { ...(prev[selectedLatest.id] ?? {}), ...patch } }))}
                    onSave={() => saveSelected()}
                    onClose={() => setDrawerOpen(false)}
                    onDelete={deleteSelected}
                    onRestore={restoreSelected}
                    onReclassify={() => setReclassify(selectedLatest)}
                    onOpenPhoto={() => setPhotoView(allRows.find((x) => x.id === selectedLatest.id) ?? selectedLatest)}
                    onRefresh={refreshRow}
                  />
                )}
              </div>

              {effRightCollapsed ? (
                narrow ? <div className="narrow-drawer-btn" title="服务器探针" onClick={() => setShowNarrowRight(true)}>◂<span>服务器探针</span></div> : <div className="pane"><div className="collapse-bar" onClick={() => setRightCollapsed(false)}>◂ 服务器探针</div></div>
              ) : (
                <ProbePanel
                  probe={probe}
                  onCollapse={() => setRightCollapsed(true)}
                  onPair={() => { setShowPair(true); setPairCode(null); }}
                  onCopyAddress={() => { const addr = probe ? probe.lan_ips.map((ip) => `https://${ip}:${probe.lan_port}`).join('\n') : ''; navigator.clipboard?.writeText(addr); toast.push('已复制服务器地址', 'success'); }}
                  onPortCheck={runPortCheck}
                  onDataDir={() => setShowDataDir(true)}
                />
              )}
            </div>
          </div>

          <div className="sheet-tabs">
            <button className={`sheet-tab ${!sheetLineId ? 'active' : ''}`} onClick={() => setSheetLineId('')}>总台账</button>
            {(master?.lines ?? []).map((l) => (
              <button key={l.id} className={`sheet-tab ${sheetLineId === l.id ? 'active' : ''}`} onClick={() => setSheetLineId(l.id)}>{l.name}</button>
            ))}
            <button className="sheet-tab" onClick={() => setActiveTab('report')}>报表</button>
            <button className="sheet-tab" onClick={() => setActiveTab('ai')}>AI分析</button>
          </div>

          <div className="statusbar">
            <span>已筛选 {rows.length} 条</span>
            <span>已选 {selectedLatest ? 1 : 0} 条</span>
            <span className={Object.keys(dirty).length > 0 ? 'dirty' : 'saved'}>
              {Object.keys(dirty).length > 0 ? `保存状态：有未保存修改（${Object.keys(dirty).length} 条）` : '保存状态：全部已保存'}
            </span>
            <span className="spacer" />
            <span title="按最近一次认证通信判断，不代表 WiFi 在线">在线设备：{devices.filter((d) => d.status === '近期通信').length} / {devices.length}（最近通信 ≤ 2 分钟）</span>
          </div>
        </>
      )}

      {activeTab === 'report' && (
        <div className="workspace" style={{ overflow: 'auto', display: 'block' }}>
          <ReportPage master={master} filter={filter} onFilterChange={(f) => { setFilter(f); loadRecords(f); }} />
        </div>
      )}

      {activeTab === 'ai' && (
        <div className="workspace" style={{ overflow: 'auto', display: 'block' }}>
          <AiPage master={master} filter={filter} rows={rows} selected={selectedLatest} onOpenRecord={(id) => { const r = allRows.find((x) => x.id === id); if (r) { setActiveTab('ledger'); selectRow(r); } }} onAiApplied={() => refresh()} />
        </div>
      )}

      {showEditor && (
        <RecordEditorModal
          initial={showEditor === 'new' ? null : showEditor}
          master={master}
          onClose={() => setShowEditor(null)}
          onSaved={(row) => {
            setShowEditor(null);
            setAllRows((prev) => {
              const exists = prev.some((x) => x.id === row.id);
              return exists ? prev.map((x) => (x.id === row.id ? row : x)) : [row, ...prev];
            });
            setSelected(row);
            setDrawerOpen(true);
            loadProbe();
            toast.push(showEditor === 'new' ? '已新增记录' : '已保存修改', 'success');
          }}
        />
      )}

      {confirmDelete && (
        <Modal title="删除记录（软删除）" size="narrow" onClose={() => setConfirmDelete(null)}
          footer={<><button className="rbtn" onClick={() => setConfirmDelete(null)}>取消</button><button className="rbtn danger" onClick={doDelete}>确认删除</button></>}>
          <div className="notice warn">删除后记录默认不在台账和报表中出现，可在“显示已删除”中恢复；删除操作会写入审计日志。</div>
          <div className="field">
            <label>删除原因</label>
            <input type="text" value={deleteReason} onChange={(e) => setDeleteReason(e.target.value)} placeholder="例如：重复录入 / 测试数据" autoFocus />
          </div>
        </Modal>
      )}

      {reclassify && (
        <ReclassifyModal row={reclassify} master={master} onClose={() => setReclassify(null)} onDone={(row) => { setReclassify(null); refreshRow(row); setAllRows((prev) => prev.map((x) => (x.id === row.id ? row : x))); toast.push('已重新归类', 'success'); }} />
      )}

      {showMaster && <MasterDataModal onClose={() => { setShowMaster(false); loadMaster(); }} onSaved={() => { loadMaster(); loadRecords(filterRef.current); }} />}
      {showPortCheck && portCheck && (
        <PortCheckModal
          result={portCheck}
          message={portCheckMsg}
          busy={firewallBusy}
          onRecheck={runPortCheck}
          onAllow={allowLanPort}
          onClose={() => { setShowPortCheck(false); setPortCheckMsg(null); }}
        />
      )}
      {showDataDir && <DataDirModal onClose={() => { setShowDataDir(false); loadProbe(); }} />}
      {showAudit && <AuditModal onClose={() => setShowAudit(false)} />}
      {showUpdateNotes && update && (
        <Modal
          title={update.has_update ? `发现新版本 v${update.latest_version}` : '检查更新'}
          onClose={() => setShowUpdateNotes(false)}
          footer={
            <>
              <button className="rbtn" onClick={() => setShowUpdateNotes(false)}>关闭</button>
              {update.has_update && update.windows_download_url && (
                <a className="rbtn primary" href={update.windows_download_url} target="_blank" rel="noreferrer">下载 Windows 版</a>
              )}
              {update.has_update && update.release_url && (
                <a className="rbtn" href={update.release_url} target="_blank" rel="noreferrer">GitHub Release</a>
              )}
            </>
          }
        >
          <div className="small muted">
            当前版本：v{update.current_version}
            {update.latest_version ? ` · 最新版本：v${update.latest_version}` : ''}
            {update.checked_at ? ` · 检查时间：${fmtLocal(update.checked_at)}` : ''}
            {update.enabled ? '' : ' · 更新检查已关闭'}
          </div>
          {update.error && <div className="notice warn" style={{ marginTop: 8 }}>{update.error}</div>}
          {update.has_update ? (
            <>
              <div className="notice info" style={{ marginTop: 8 }}>
                下载 Windows 单文件 exe 覆盖旧程序后重启即可；手机端打开 APP 会自动提示，也可在“设置 → 检查更新”中查看。
              </div>
              <div className="update-notes">{update.release_notes || '（该版本未填写更新说明）'}</div>
            </>
          ) : (
            <div className="notice success" style={{ marginTop: 8 }}>
              {update.latest_version ? `当前已是最新版本（v${update.latest_version}）。` : '暂未获取到发布信息，请稍后重试。'}
            </div>
          )}
        </Modal>
      )}
      {showExport && <RecordsExport defaultFilter={filter} selected={selectedLatest} onClose={() => setShowExport(false)} />}
      {showPhoneImport && <PhoneExportImport onClose={() => setShowPhoneImport(false)} onImported={() => refresh()} />}
      {showTextImport && <TextLedgerImport onClose={() => setShowTextImport(false)} onImported={() => refresh()} />}

      {showPair && (
        <PairingModal
          pairCode={pairCode}
          pairLoading={pairLoading}
          devices={devices}
          onClose={() => setShowPair(false)}
          onGenerate={async () => {
            setPairLoading(true);
            try {
              const res = await api.post<{ code: string; expires_at: string }>('/api/admin/pairing-codes', {});
              setPairCode(res);
              loadProbe();
            } catch (e) { showToastError(e); } finally { setPairLoading(false); }
          }}
          onRevoke={async (d) => {
            if (!window.confirm(`确定撤销设备“${d.name}”？撤销后该手机无法上传，需要重新配对。`)) return;
            try { await api.post(`/api/admin/devices/${d.id}/revoke`, { reason: '管理员撤销设备' }); toast.push('已撤销设备', 'success'); loadProbe(); } catch (e) { showToastError(e); }
          }}
        />
      )}

      {photoView && (
        <PhotoViewerModal row={allRows.find((x) => x.id === photoView.id) ?? photoView} onClose={() => setPhotoView(null)} />
      )}

      {showNarrowLeft && (
        <div className="narrow-drawer-backdrop" onMouseDown={(e) => { if (e.target === e.currentTarget) setShowNarrowLeft(false); }}>
          <div className="narrow-drawer narrow-left">
            <div className="modal-header"><span className="grow">工作表 / 筛选</span><button className="close-x" onClick={() => setShowNarrowLeft(false)}>×</button></div>
            <div className="pane-body">
              <div className="side-section">
                <h4>工作表</h4>
                <ul className="sheet-list">
                  <li className={!sheetLineId ? 'active' : ''} onClick={() => { setSheetLineId(''); setShowNarrowLeft(false); }}>
                    <span>总台账</span><span className="count">{allRows.length}</span>
                  </li>
                  {(master?.lines ?? []).map((l) => (
                    <li key={l.id} className={sheetLineId === l.id ? 'active' : ''} onClick={() => { setSheetLineId(l.id); setShowNarrowLeft(false); }}>
                      <span>{l.name}</span><span className="count">{allRows.filter((r) => r.lineId === l.id).length}</span>
                    </li>
                  ))}
                </ul>
              </div>
              <div className="side-section">
                <h4>快捷筛选</h4>
                <div className="filter-row">
                  <label>关键词</label>
                  <input id="narrow-filter-keyword" type="text" placeholder="问题 / 分析 / 记录人" defaultValue={filter.keyword ?? ''}
                    onKeyDown={(e) => { if (e.key === 'Enter') { applyFilter({ ...filter, keyword: (e.target as HTMLInputElement).value }); setShowNarrowLeft(false); } }} />
                </div>
                <div className="filter-row">
                  <label>业务日期从</label>
                  <input type="date" value={filter.date_from ?? ''} onChange={(e) => applyFilter({ ...filter, date_from: e.target.value })} />
                </div>
                <div className="filter-row">
                  <label>业务日期到</label>
                  <input type="date" value={filter.date_to ?? ''} onChange={(e) => applyFilter({ ...filter, date_to: e.target.value })} />
                </div>
                <div className="filter-row">
                  <label>班次</label>
                  <select value={filter.shift_id ?? ''} onChange={(e) => applyFilter({ ...filter, shift_id: e.target.value })}>
                    <option value="">全部班次</option>
                    {(master?.shifts ?? []).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
                  </select>
                </div>
                <div className="filter-row">
                  <label>状态</label>
                  <select value={filter.status ?? ''} onChange={(e) => applyFilter({ ...filter, status: e.target.value })}>
                    <option value="">全部</option>
                    <option value="open">进行中</option>
                    <option value="closed">已完成</option>
                  </select>
                </div>
                <div className="filter-row">
                  <label>线体</label>
                  <select value={filter.line_id ?? ''} onChange={(e) => applyFilter({ ...filter, line_id: e.target.value }, { keepSheet: true })}>
                    <option value="">全部线体</option>
                    {(master?.lines ?? []).map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
                  </select>
                </div>
                <div className="filter-row">
                  <label>工位</label>
                  <input key={`narrow-filter-station-${filter.station ?? ''}`} type="text" placeholder="输入工位（模糊匹配）" defaultValue={filter.station ?? ''}
                    onKeyDown={(e) => { if (e.key === 'Enter') { applyFilter({ ...filter, station: (e.target as HTMLInputElement).value.trim() }); setShowNarrowLeft(false); } }}
                    onBlur={(e) => { if (e.target.value.trim() !== (filter.station ?? '')) applyFilter({ ...filter, station: e.target.value.trim() }); }} />
                </div>
                <button className="rbtn" style={{ width: '100%', justifyContent: 'center' }} onClick={() => { applyFilter({ page: 1, page_size: 500, sort_by: 'occurred_start', sort_dir: 'desc' }); setShowNarrowLeft(false); }}>
                  清空筛选
                </button>
              </div>
            </div>
          </div>
        </div>
      )}

      {showNarrowRight && (
        <div className="narrow-drawer-backdrop" onMouseDown={(e) => { if (e.target === e.currentTarget) setShowNarrowRight(false); }}>
          <div className="narrow-drawer narrow-right">
            <ProbePanel
              probe={probe}
              onCollapse={() => setShowNarrowRight(false)}
              onPair={() => { setShowNarrowRight(false); setShowPair(true); setPairCode(null); }}
              onCopyAddress={() => { const addr = probe ? probe.lan_ips.map((ip) => `https://${ip}:${probe.lan_port}`).join('\n') : ''; navigator.clipboard?.writeText(addr); toast.push('已复制服务器地址', 'success'); }}
              onPortCheck={runPortCheck}
              onDataDir={() => { setShowNarrowRight(false); setShowDataDir(true); }}
            />
          </div>
        </div>
      )}
    </div>
  );
}

function ProbePanel({ probe, onCollapse, onPair, onCopyAddress, onPortCheck, onDataDir }: {
  probe: ProbeInfo | null; onCollapse: () => void; onPair: () => void; onCopyAddress: () => void; onPortCheck: () => void; onDataDir: () => void;
}) {
  const uptime = (s: number) => {
    const d = Math.floor(s / 86400); const h = Math.floor((s % 86400) / 3600); const m = Math.floor((s % 3600) / 60);
    return d > 0 ? `${d}天 ${h}小时 ${m}分` : h > 0 ? `${h}小时 ${m}分` : `${m}分 ${Math.floor(s % 60)}秒`;
  };
  return (
    <div className="pane">
      <div className="pane-header"><span className="grow">服务器探针</span><button className="close-x" title="收起" onClick={onCollapse}>▸</button></div>
      <div className="pane-body">
        {!probe && <div className="muted small">正在连接服务…</div>}
        {probe && (
          <>
            <div className="kv"><span className="k">服务状态</span><span className="v"><span className="dot green" />{probe.status}</span></div>
            <div className="kv"><span className="k">服务端版本</span><span className="v">{probe.version}</span></div>
            <div className="kv"><span className="k">服务名称</span><span className="v">{probe.server_name}</span></div>
            <div className="kv"><span className="k">局域网 IP</span><span className="v mono" style={{ wordBreak: 'normal', overflowWrap: 'anywhere' }}>
              {(probe.lan_ips ?? []).length === 0 ? '—' : (probe.lan_ips ?? []).map((ip) => <div key={ip}>{ip}:{probe.lan_port}</div>)}
            </span></div>
            <div className="kv"><span className="k">监听端口</span><span className="v">{probe.lan_port}（HTTPS）/ {probe.local_port}（本机）</span></div>
            <div className="kv"><span className="k">运行时长</span><span className="v">{uptime(probe.uptime_seconds)}</span></div>
            <div className="kv"><span className="k">证书指纹（短）</span><span className="v mono">{probe.cert_fingerprint_short}</span></div>
            <div className="kv"><span className="k">数据目录</span><span className="v mono" style={{ overflowWrap: 'anywhere' }}>{probe.data_dir}</span></div>
            <div className="kv"><span className="k">数据目录剩余</span><span className={`v ${probe.disk_warn ? 'badge deleted' : ''}`}>{fmtGB(probe.disk_free_bytes)}</span></div>
            <div className="kv"><span className="k">记录总数</span><span className="v">{probe.total_records}</span></div>
            <div className="kv"><span className="k">今日记录（业务日期）</span><span className="v">{probe.today_records}</span></div>
            <div className="kv"><span className="k">最近设备通信</span><span className="v">{fmtLocal(probe.last_upload_at) || '—'}</span></div>
            {probe.disk_warn && <div className="notice warn mt8">磁盘剩余空间低于 5 GB，请尽快清理或扩容。</div>}
            {probe.lan_firewall_allowed === false && (
              <div className="notice warn mt8">
                Windows 防火墙尚未放行入站 TCP {probe.lan_port}（当前网络：{probe.lan_firewall_profiles}），手机将无法连接。
                <div style={{ marginTop: 6 }}><button className="rbtn" onClick={onPortCheck}>检测并自动放行…</button></div>
              </div>
            )}
            <div className="gap8 mt8 mb8">
              <button className="rbtn primary" onClick={onPair}>生成配对码</button>
              <button className="rbtn" onClick={onCopyAddress}>复制地址</button>
            </div>
            <button className="rbtn mt8" style={{ width: '100%', justifyContent: 'center' }} onClick={onDataDir}>更改数据目录…</button>
            <button className="rbtn mt8" style={{ width: '100%', justifyContent: 'center' }} onClick={onPortCheck}>检测端口 / 防火墙</button>
            <h4 style={{ margin: '14px 0 6px', fontSize: 12, color: 'var(--muted)' }}>已配对设备</h4>
            {probe.devices.length === 0 && <div className="muted small">暂无配对设备</div>}
            {probe.devices.map((d) => (
              <div className="device-card" key={d.id}>
                <div className="name">
                  <span>{d.name}</span>
                  <Badge kind={d.status === '近期通信' ? 'closed' : d.status === '已撤销' ? 'deleted' : 'gray'}>{d.status}</Badge>
                </div>
                <div className="muted">{d.platform}{d.app_version ? ` · v${d.app_version}` : ''}</div>
                <div className="muted">最后通信：{fmtLocal(d.last_seen_at) || '从未'}</div>
                <div className="muted">IP：{d.last_ip ?? '—'} · 累计上传 {d.upload_count}</div>
              </div>
            ))}
            <div className="small muted mt8">状态说明：“近期通信”=距最近一次认证通信不超过 2 分钟；不代表手机 WiFi 在线。</div>
          </>
        )}
      </div>
    </div>
  );
}

function fmtGB(bytes: number) {
  if (bytes >= 1024 ** 3) return `${(bytes / 1024 ** 3).toFixed(1)} GB`;
  return `${(bytes / 1024 ** 2).toFixed(0)} MB`;
}

function PortCheckModal({ result, message, busy, onRecheck, onAllow, onClose }: {
  result: PortCheckResult; message: string | null; busy: boolean; onRecheck: () => void; onAllow: () => void; onClose: () => void;
}) {
  return (
    <Modal
      title="端口与防火墙检测"
      size="narrow"
      onClose={onClose}
      footer={
        <>
          {!result.ok && (
            <button className="rbtn primary" onClick={onAllow} disabled={busy}>{busy ? '等待管理员授权…' : '自动放行端口（需管理员授权）'}</button>
          )}
          <button className="rbtn" onClick={onRecheck} disabled={busy}>{busy ? '检测中…' : '重新检测'}</button>
          <button className="rbtn" onClick={onClose}>关闭</button>
        </>
      }
    >
      <div className={`notice ${result.ok ? 'success' : 'warn'}`}>{result.summary}</div>
      {message && <div className="notice info mt8">{message}</div>}
      <div className="mt8">
        <div className="kv"><span className="k">局域网端口（手机）</span><span className="v">{result.lan_port}（HTTPS）· {result.listening ? '正在监听' : '未监听'}</span></div>
        <div className="kv"><span className="k">本机工作台端口</span><span className="v">127.0.0.1:{result.local_port}</span></div>
        <div className="kv"><span className="k">当前网络类别</span><span className="v">{result.current_profiles}</span></div>
        <div className="kv"><span className="k">Windows 防火墙</span><span className="v">{result.firewall_enabled ? '已开启' : '未开启'} · {result.firewall_allows ? '已放行' : '未放行'}</span></div>
        <div className="kv"><span className="k">放行规则</span><span className="v">{result.matched_rules.length > 0 ? result.matched_rules.join('、') : '（未找到）'}</span></div>
        <div className="kv"><span className="k">管理员权限</span><span className="v">{result.is_admin ? '当前进程已是管理员' : '当前非管理员（自动放行会弹出 UAC 授权，需在服务器本机确认）'}</span></div>
      </div>
      <h4 style={{ margin: '12px 0 6px', fontSize: 12, color: 'var(--muted)' }}>排查提示</h4>
      <ul className="small" style={{ margin: 0, paddingLeft: 18 }}>
        {result.tips.map((t, i) => <li key={i} style={{ marginBottom: 4 }}>{t}</li>)}
      </ul>
    </Modal>
  );
}

type DataDirInfoResp = {
  data_dir: string;
  source: string;
  changeable: boolean;
  config_file: string;
  configured_dir: string | null;
  default_dir: string;
};

const DATA_DIR_SOURCE_LABEL: Record<string, string> = {
  default: '默认位置（exe 同目录下的 data\\）',
  config: '界面保存的设置（上次更改，重启后生效）',
  arg: '启动参数 --data-dir',
  env: '环境变量 PROBLEMLEDGER_DATA_DIR'
};

function DataDirModal({ onClose }: { onClose: () => void }) {
  const toast = useToast();
  const [info, setInfo] = useState<DataDirInfoResp | null>(null);
  const [newDir, setNewDir] = useState('');
  const [migrate, setMigrate] = useState(true);
  const [busy, setBusy] = useState(false);
  const [picking, setPicking] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<{ data_dir: string; message: string } | null>(null);

  const load = async () => {
    try { setInfo(await api.get<DataDirInfoResp>('/api/admin/data-dir')); } catch (e) { setError(errMsg(e)); }
  };
  useEffect(() => { load(); }, []);

  const pick = async () => {
    setPicking(true); setError(null);
    try {
      const r = await api.post<{ path: string | null }>('/api/admin/data-dir/pick', {});
      if (r.path) setNewDir(r.path);
      else toast.push('未选择目录（或无法打开文件夹选择框），可直接在输入框中填写路径', 'info');
    } catch (e) { setError(errMsg(e)); } finally { setPicking(false); }
  };

  const save = async () => {
    if (!info) return;
    const dir = newDir.trim();
    if (!dir) { setError('请填写或选择新的数据目录。'); return; }
    if (migrate && !window.confirm(`将把当前数据（ledger.db、照片、证书）复制到：\n${dir}\n\n原目录数据保留不动。继续吗？`)) return;
    setBusy(true); setError(null);
    try {
      const r = await api.post<{ ok: boolean; data_dir: string; migrated: boolean; copied_bytes: number; message: string }>('/api/admin/data-dir', { new_dir: dir, migrate });
      setResult({ data_dir: r.data_dir, message: r.message });
      toast.push('数据目录已保存，重启服务端后生效', 'success');
      await load();
    } catch (e) { setError(errMsg(e)); } finally { setBusy(false); }
  };

  const reset = async () => {
    setBusy(true); setError(null);
    try {
      await api.post('/api/admin/data-dir/reset', {});
      toast.push('已取消已保存的数据目录更改', 'success');
      setResult(null); setNewDir('');
      await load();
    } catch (e) { setError(errMsg(e)); } finally { setBusy(false); }
  };

  const normPath = (p: string) => p.replace(/[\\/]+$/, '').toLowerCase();
  const pending = !!info?.configured_dir && info.configured_dir.length > 0 && normPath(info.configured_dir) !== normPath(info.data_dir);

  return (
    <Modal
      title="数据目录（数据存放位置）"
      onClose={onClose}
      footer={<>
        <button className="rbtn" onClick={onClose}>关闭</button>
        {info && (pending || info.source === 'config') && (
          <button className="rbtn" onClick={reset} disabled={busy}>{pending ? '取消已保存的更改' : '恢复默认数据目录'}</button>
        )}
        <button className="rbtn primary" onClick={save} disabled={busy || !info?.changeable}>{busy ? '保存中…' : '保存数据目录'}</button>
      </>}
    >
      {error && <div className="notice error">{error}</div>}
      {!info && !error && <div className="muted">加载中…</div>}
      {info && (
        <>
          {!info.changeable && (
            <div className="notice warn">当前数据目录由{DATA_DIR_SOURCE_LABEL[info.source] ?? info.source}指定，界面无法修改；请去掉该参数/环境变量后重启服务端再试。</div>
          )}
          <div className="field">
            <label>当前数据目录（正在使用）</label>
            <input type="text" readOnly value={info.data_dir} className="mono" />
          </div>
          <div className="small muted mb8">
            包含 ledger.db（记录/主数据/设备/审计）、photos\、certs\、logs\、backups\；来源：{DATA_DIR_SOURCE_LABEL[info.source] ?? info.source}。
            {pending && (
              <div style={{ marginTop: 4 }}>已保存的新目录：<span className="mono">{info.configured_dir}</span>（<b>重启服务端后生效</b>）</div>
            )}
          </div>
          {result && <div className="notice success">{result.message} 新数据目录：{result.data_dir}</div>}
          <div className="field">
            <label>新的数据目录（完整路径，例如 D:\ProblemLedgerData）</label>
            <div className="gap8">
              <input type="text" value={newDir} onChange={(e) => setNewDir(e.target.value)} placeholder="D:\ProblemLedgerData"
                style={{ flex: 1, minWidth: 260 }} disabled={!info.changeable} />
              <button className="rbtn" onClick={pick} disabled={!info.changeable || picking}>{picking ? '请选择…' : '浏览…'}</button>
            </div>
            <div className="small muted" style={{ marginTop: 4 }}>
              “浏览…”会在服务端电脑上弹出文件夹选择对话框；也可以直接粘贴或输入路径。默认目录：<span className="mono">{info.default_dir}</span>
            </div>
          </div>
          <label className="gap8 small" style={{ marginTop: 8 }}>
            <input type="checkbox" checked={migrate} onChange={(e) => setMigrate(e.target.checked)} disabled={!info.changeable} />
            迁移现有数据：把 ledger.db、photos、certs 复制到新目录（推荐；原目录数据保留不动）
          </label>
          {!migrate && (
            <div className="notice warn mt8">不迁移：重启后将在新目录创建全新空台账（原目录数据仍在旧目录，不会自动迁回）。</div>
          )}
          <div className="notice info mt8">
            保存后需重启服务端才生效：托盘右键“退出服务（关闭进程）”，再重新运行 ProblemLedger.exe。证书会一并复制，已配对手机无需重新配对。
          </div>
        </>
      )}
    </Modal>
  );
}

function PairingModal({ pairCode, pairLoading, devices, onClose, onGenerate, onRevoke }: {
  pairCode: { code: string; expires_at: string } | null; pairLoading: boolean; devices: Device[];
  onClose: () => void; onGenerate: () => void; onRevoke: (d: Device) => void;
}) {
  return (
    <Modal title="设备配对与设备列表" onClose={onClose} footer={<button className="rbtn" onClick={onClose}>关闭</button>}>
      <div className="notice info">
        在手机 APP“服务器”页点击“查找服务器”，选中本服务端后输入下面的 6 位配对码。配对码 5 分钟内有效、只能使用一次。
      </div>
      {pairCode ? (
        <div>
          <div className="pair-code">{pairCode.code}</div>
          <div className="small muted" style={{ textAlign: 'center' }}>有效期至：{new Date(pairCode.expires_at).toLocaleTimeString('zh-CN')}</div>
        </div>
      ) : (
        <div className="muted small mb8">尚未生成配对码</div>
      )}
      <div className="gap8 mb8">
        <button className="rbtn primary" onClick={onGenerate} disabled={pairLoading}>{pairLoading ? '生成中…' : pairCode ? '重新生成' : '生成配对码'}</button>
      </div>
      <table className="data-table">
        <thead><tr><th>设备</th><th>平台/版本</th><th>最后通信</th><th>IP</th><th>上传数</th><th>状态</th><th></th></tr></thead>
        <tbody>
          {devices.length === 0 && <tr><td colSpan={7} className="muted">暂无配对设备</td></tr>}
          {devices.map((d) => (
            <tr key={d.id}>
              <td>{d.name}</td>
              <td>{d.platform} {d.app_version ?? ''}</td>
              <td>{fmtLocal(d.last_seen_at) || '—'}</td>
              <td>{d.last_ip ?? '—'}</td>
              <td>{d.upload_count}</td>
              <td><Badge kind={d.status === '近期通信' ? 'closed' : d.status === '已撤销' ? 'deleted' : 'gray'}>{d.status}</Badge></td>
              <td>{!d.revoked_at && <button className="rbtn danger" onClick={() => onRevoke(d)}>撤销</button>}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </Modal>
  );
}

function PhotoViewerModal({ row, onClose }: { row: RecordRow; onClose: () => void }) {
  const [urls, setUrls] = useState<string[]>([]);
  useEffect(() => {
    let active = true;
    const created: string[] = [];
    (async () => {
      const list: string[] = [];
      for (const ph of row.photos ?? []) {
        if (ph.deletedAt) continue;
        try {
          const res = await api.raw(`/api/admin/photos/${ph.sha256}`, 'GET');
          const blob = await res.blob();
          const url = URL.createObjectURL(blob);
          created.push(url);
          list.push(url);
        } catch { /* skip */ }
      }
      if (active) setUrls(list);
    })();
    return () => { active = false; created.forEach((u) => URL.revokeObjectURL(u)); };
  }, [row.id]);
  const photos = (row.photos ?? []).filter((p) => !p.deletedAt);
  return (
    <Modal title={`照片查看 · ${row.stationName ?? row.stationNameSnapshot ?? ''}`} size="wide" onClose={onClose} footer={<button className="rbtn" onClick={onClose}>关闭</button>}>
      {photos.length === 0 && <div className="muted">该记录没有照片</div>}
      <div className="photo-grid">
        {photos.map((ph, i) => (
          <div key={ph.id} className="photo-item">
            {urls[i] ? <img src={urls[i]} alt="" /> : <div className="muted">加载中…</div>}
            <div className="small muted">{sourceLabel(ph.source)} · {fmtLocal(ph.capturedAt)}</div>
          </div>
        ))}
      </div>
    </Modal>
  );
}

function ReportPage({ master, filter, onFilterChange }: {
  master: MasterData | null; filter: RecordFilter; onFilterChange: (f: RecordFilter) => void;
}) {
  const toast = useToast();
  const pushToast = toast.push;
  const [reportType, setReportType] = useState('日报');
  const [busy, setBusy] = useState(false);
  const [aiSummary, setAiSummary] = useState('');
  const [reportRows, setReportRows] = useState<RecordRow[]>([]);
  const [reportTotal, setReportTotal] = useState(0);
  const [loadingRows, setLoadingRows] = useState(false);

  // 报表页统计必须覆盖筛选条件下的全部记录（台账列表只加载单页 500 条）：按 1000 条一页逐页取全
  const loadAllRows = useCallback(async () => {
    setLoadingRows(true);
    try {
      const collected: RecordRow[] = [];
      let total = 0;
      for (let page = 1; page <= 50; page++) {
        const query = { ...filter, page, page_size: 1000, sort_by: 'occurred_start', sort_dir: 'asc' };
        const res = await api.get<RecordList>(`/api/admin/records${buildQuery(query)}`);
        total = res.total;
        collected.push(...res.items);
        if (collected.length >= res.total || res.items.length === 0) break;
      }
      setReportRows(collected);
      setReportTotal(total);
    } catch (e) {
      pushToast(errMsg(e), 'error');
    } finally {
      setLoadingRows(false);
    }
  }, [filter, pushToast]);

  useEffect(() => { loadAllRows(); }, [loadAllRows]);

  const summary = useMemo(() => {
    const closed = reportRows.filter((r) => r.status === 'closed').length;
    const open = reportRows.filter((r) => r.status === 'open').length;
    const byLine = new Map<string, { key: string; name: string; count: number; closed: number; open: number; photos: number }>();
    for (const r of reportRows) {
      const name = r.lineName ?? r.lineNameSnapshot ?? r.lineId;
      const cur = byLine.get(r.lineId) ?? { key: r.lineId, name, count: 0, closed: 0, open: 0, photos: 0 };
      cur.count++; if (r.status === 'closed') cur.closed++; else cur.open++; cur.photos += r.photoCount;
      byLine.set(r.lineId, cur);
    }
    const byShift = new Map<string, number>();
    for (const r of reportRows) byShift.set(r.shiftName ?? '未归类', (byShift.get(r.shiftName ?? '未归类') ?? 0) + 1);
    return { closed, open, byLine: [...byLine.values()], byShift: [...byShift.entries()] };
  }, [reportRows]);

  const exportExcel = async () => {
    setBusy(true);
    try {
      const res = await api.raw('/api/admin/reports', 'POST', { filter: { ...filter, page: 1, page_size: 100000, sort_by: 'occurred_start', sort_dir: 'asc' }, report_type: reportType, ai_summary: aiSummary || undefined });
      const blob = await res.blob();
      const cd = res.headers.get('Content-Disposition') ?? '';
      let fileName = `焊装问题台账_${reportType}.xlsx`;
      const m = /filename\*=UTF-8''([^;]+)/i.exec(cd) ?? /filename="?([^";]+)"?/i.exec(cd);
      if (m) { try { fileName = decodeURIComponent(m[1]); } catch { /* keep default */ } }
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url; a.download = fileName; a.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 5000);
      toast.push('已导出 Excel', 'success');
    } catch (e) { toast.push(errMsg(e), 'error'); } finally { setBusy(false); }
  };

  const printPage = () => {
    const w = window.open('', '_blank', 'width=1000,height=800');
    if (!w) { toast.push('浏览器拦截了弹出窗口，请允许后重试', 'warn'); return; }
    const esc = (s: string) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
    const html = `<!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><title>焊装问题台账 - ${esc(reportType)}</title>
      <style>body{font-family:'Microsoft YaHei',sans-serif;font-size:12px;padding:16px}h1{font-size:18px}h2{font-size:14px;margin:14px 0 6px}
      table{border-collapse:collapse;width:100%;margin-bottom:12px}th,td{border:1px solid #999;padding:4px 6px;text-align:left;vertical-align:top}
      th{background:#eef2f0}.muted{color:#666}.meta{display:flex;gap:18px;flex-wrap:wrap;margin-bottom:8px}</style></head><body>
      <h1>焊装现场问题台账报表（${esc(reportType)}）</h1>
      <div class="meta"><span>业务日期：${esc(filter.date_from ?? '不限')} ~ ${esc(filter.date_to ?? '不限')}</span>
      <span>班次：${esc(master?.shifts.find((s) => s.id === filter.shift_id)?.name ?? '全部')}</span>
      <span>线体：${esc(master?.lines.find((l) => l.id === filter.line_id)?.name ?? '全部')}</span>
      <span>生成时间：${new Date().toLocaleString('zh-CN')}</span></div>
      <h2>概览</h2><table><tr><th>记录总数</th><th>已完成</th><th>进行中</th></tr><tr><td>${reportRows.length}</td><td>${summary.closed}</td><td>${summary.open}</td></tr></table>
      <h2>问题明细</h2>      <table><tr><th>业务日期</th><th>班次</th><th>线体</th><th>工位</th><th>问题归属</th><th>发生开始</th><th>发生结束</th><th>状态</th><th>问题</th><th>简单分析</th><th>处理与解决</th><th>记录人</th></tr>
      ${reportRows.map((r) => `<tr><td>${esc(r.businessDate ?? '')}</td><td>${esc(r.shiftName ?? '')}</td><td>${esc(r.lineName ?? r.lineNameSnapshot ?? r.lineId)}</td><td>${esc(r.stationName ?? r.stationNameSnapshot ?? r.stationId)}</td><td>${esc(r.ownershipName ?? '')}</td><td>${esc(fmtLocal(r.occurredStart))}</td><td>${esc(fmtLocal(r.occurredEnd))}</td><td>${r.status === 'closed' ? '已完成' : '进行中'}</td><td>${esc(r.problem)}</td><td>${esc(r.analysis)}</td><td>${esc(r.resolution)}</td><td>${esc(r.operatorLabel ?? '')}</td></tr>`).join('')}
      </table>
      ${aiSummary ? `<h2>AI 辅助摘要（AI 生成，需人工复核）</h2><pre>${esc(aiSummary)}</pre>` : ''}
      <script>window.onload=function(){window.print();}</script></body></html>`;
    w.document.open();
    w.document.write(html);
    w.document.close();
  };

  return (
    <div className="center-page">
      <h2>报表</h2>
      <div className="muted small">报表按“业务日期 + 班次”归属统计；软删除记录默认不计入；统计结果为“截至当前”的当前状态。</div>
      <div className="toolbar-row mt8">
        <label>报表类型
          <select value={reportType} onChange={(e) => setReportType(e.target.value)}>
            <option>日报</option><option>班报</option><option>线体报表</option>
          </select>
        </label>
        <label>业务日期从 <input type="date" value={filter.date_from ?? ''} onChange={(e) => onFilterChange({ ...filter, date_from: e.target.value })} /></label>
        <label>到 <input type="date" value={filter.date_to ?? ''} onChange={(e) => onFilterChange({ ...filter, date_to: e.target.value })} /></label>
        <label>班次
          <select value={filter.shift_id ?? ''} onChange={(e) => onFilterChange({ ...filter, shift_id: e.target.value })}>
            <option value="">全部班次</option>
            {(master?.shifts ?? []).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </select>
        </label>
        <label>线体
          <select value={filter.line_id ?? ''} onChange={(e) => onFilterChange({ ...filter, line_id: e.target.value })}>
            <option value="">全部线体</option>
            {(master?.lines ?? []).map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}
          </select>
        </label>
        <button className="rbtn" onClick={loadAllRows} disabled={loadingRows}>{loadingRows ? '查询中…' : '查询'}</button>
        <button className="rbtn primary" onClick={exportExcel} disabled={busy}>{busy ? '导出中…' : '导出 Excel'}</button>
        <button className="rbtn" onClick={printPage} disabled={reportRows.length === 0}>打印 / 另存 PDF</button>
      </div>
      <div className="gap8 mb8">
        <input type="text" style={{ minWidth: 380, border: '1px solid #d0d7de', borderRadius: 3, padding: '4px 7px' }} placeholder="可选：填入 AI 辅助摘要，导出时作为单独工作表（保留 AI 标识）" value={aiSummary} onChange={(e) => setAiSummary(e.target.value)} />
      </div>
      <div className="pane">
        <div className="pane-header">概览（筛选结果 {reportRows.length} 条 / 服务端总计 {reportTotal} 条{loadingRows ? '，加载中…' : ''}）</div>
        <div className="pane-body">
          <div className="gap8" style={{ marginBottom: 10 }}>
            <span className="badge gray">记录总数 {reportRows.length}</span>
            <span className="badge closed">已完成 {summary.closed}</span>
            <span className="badge open">进行中 {summary.open}</span>
            {summary.byShift.map(([name, count]) => <span key={name} className="badge blue">{name}：{count}</span>)}
          </div>
          <table className="data-table" style={{ marginBottom: 14 }}>
            <thead><tr><th>线体</th><th>本期记录数</th><th>已完成</th><th>进行中</th><th>照片数</th></tr></thead>
            <tbody>
              {summary.byLine.map((l) => <tr key={l.key}><td>{l.name}</td><td>{l.count}</td><td>{l.closed}</td><td>{l.open}</td><td>{l.photos}</td></tr>)}
              {summary.byLine.length === 0 && <tr><td colSpan={5} className="muted">当前筛选下没有记录</td></tr>}
            </tbody>
          </table>
          <h3>问题明细</h3>
          <div style={{ maxHeight: 420, overflow: 'auto' }}>
            <table className="data-table">
              <thead><tr><th>业务日期</th><th>班次</th><th>线体</th><th>工位</th><th>问题归属</th><th>发生开始</th><th>状态</th><th>问题</th><th>记录人</th></tr></thead>
              <tbody>
                {reportRows.map((r) => (
                  <tr key={r.id}>
                    <td>{r.businessDate}</td><td>{r.shiftName}</td><td>{r.lineName ?? r.lineNameSnapshot ?? r.lineId}</td><td>{r.stationName ?? r.stationNameSnapshot ?? r.stationId}</td>
                    <td>{r.ownershipName ?? ''}</td>
                    <td>{fmtLocal(r.occurredStart)}</td>
                    <td><Badge kind={r.status === 'closed' ? 'closed' : 'open'}>{statusLabel(r.status)}</Badge></td>
                    <td>{r.problem}</td><td>{r.operatorLabel}</td>
                  </tr>
                ))}
                {reportRows.length === 0 && <tr><td colSpan={9} className="muted">当前筛选下没有记录</td></tr>}
              </tbody>
            </table>
          </div>
        </div>
      </div>
    </div>
  );
}

function AiPage({ master, filter, rows, selected, onOpenRecord, onAiApplied }: {
  master: MasterData | null; filter: RecordFilter; rows: RecordRow[]; selected: RecordRow | null;
  onOpenRecord: (id: string) => void; onAiApplied: () => void;
}) {
  const toast = useToast();
  const [providers, setProviders] = useState<import('../types').AiProvider[]>([]);
  const [runs, setRuns] = useState<import('../types').AiRun[]>([]);
  const [providerId, setProviderId] = useState('');
  const [taskType, setTaskType] = useState('handover_summary');
  const [includeOperator, setIncludeOperator] = useState(true);
  const [scope, setScope] = useState<'filtered' | 'selected'>('filtered');
  const [confirming, setConfirming] = useState(false);
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState<any>(null);
  const [showProviderForm, setShowProviderForm] = useState(false);
  const [editingProvider, setEditingProvider] = useState<import('../types').AiProvider | null>(null);
  const [form, setForm] = useState({ display_name: '', base_url: '', api_key: '', model: '', timeout_seconds: 60, max_tokens: 2048, enabled: true });

  const load = async () => {
    try {
      setProviders(await api.get('/api/admin/ai/providers'));
      setRuns(await api.get('/api/admin/ai/runs'));
    } catch (e) { toast.push(errMsg(e), 'error'); }
  };
  useEffect(() => { load(); }, []);

  const recordsToSend = scope === 'selected' && selected ? [selected] : rows;
  const enabledProviders = providers.filter((p) => p.enabled);

  const openProviderForm = (p: import('../types').AiProvider | null) => {
    setEditingProvider(p);
    if (p) setForm({ display_name: p.display_name, base_url: p.base_url, api_key: '', model: p.model, timeout_seconds: p.timeout_seconds, max_tokens: p.max_tokens, enabled: p.enabled });
    else setForm({ display_name: 'DeepSeek', base_url: 'https://api.deepseek.com', api_key: '', model: 'deepseek-chat', timeout_seconds: 60, max_tokens: 2048, enabled: true });
    setShowProviderForm(true);
  };

  const saveProvider = async () => {
    try {
      await api.put('/api/admin/ai/providers', { ...form, id: editingProvider?.id, api_key: form.api_key || undefined });
      setShowProviderForm(false);
      toast.push('AI 配置已保存', 'success');
      load();
    } catch (e) { toast.push(errMsg(e), 'error'); }
  };

  const testProvider = async (p: import('../types').AiProvider) => {
    try {
      const r = await api.post<{ ok: boolean; latency_ms: number; message: string }>(`/api/admin/ai/providers/${p.id}/test`, {});
      toast.push(r.ok ? `连接成功（${r.latency_ms} ms）` : `测试失败：${r.message}`, r.ok ? 'success' : 'error');
    } catch (e) { toast.push(errMsg(e), 'error'); }
  };

  const runTask = async () => {
    setConfirming(false);
    setBusy(true);
    setResult(null);
    try {
      const body: Record<string, unknown> = { task_type: taskType, provider_id: providerId || undefined, include_operator: includeOperator };
      if (scope === 'selected' && selected) body.record_ids = [selected.id];
      else body.filter = { ...filter, page: 1, page_size: 500 };
      const r = await api.post<any>('/api/admin/ai/tasks', body);
      setResult(r);
      if (r.status === 'succeeded') toast.push(`AI 分析完成（${r.duration_ms} ms）`, 'success');
      else toast.push(r.error ?? 'AI 分析未通过校验', 'error');
      load();
    } catch (e) { toast.push(errMsg(e), 'error'); } finally { setBusy(false); }
  };

  return (
    <div className="center-page" style={{ maxWidth: 1280 }}>
      <h2>AI 分析</h2>
      <div className="notice warn">AI 只做建议，不自动修改台账。调用前需人工确认，数据将发送到所选 AI 服务商（默认不发送照片）。</div>
      <div className="pane mb8">
        <div className="pane-header">AI 服务配置<button className="rbtn" style={{ marginLeft: 'auto' }} onClick={() => openProviderForm(null)}>新增配置</button></div>
        <div className="pane-body">
          <table className="data-table">
            <thead><tr><th>名称</th><th>Base URL</th><th>模型</th><th>Key</th><th>启用</th><th>操作</th></tr></thead>
            <tbody>
              {providers.length === 0 && <tr><td colSpan={6} className="muted">尚未配置 AI 服务（AI 默认不配置、不启用；未配置时人工记录、报表全部不受影响）</td></tr>}
              {providers.map((p) => (
                <tr key={p.id}>
                  <td>{p.display_name}</td><td className="mono">{p.base_url}</td><td>{p.model}</td><td>{p.api_key_masked}</td>
                  <td>{p.enabled ? <Badge kind="closed">已启用</Badge> : <Badge kind="gray">停用</Badge>}</td>
                  <td className="gap8">
                    <button className="rbtn" onClick={() => openProviderForm(p)}>编辑</button>
                    <button className="rbtn" onClick={() => testProvider(p)}>测试连接</button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>
      <div className="pane mb8">
        <div className="pane-header">发起分析任务</div>
        <div className="pane-body">
          <div className="toolbar-row">
            <label>任务
              <select value={taskType} onChange={(e) => setTaskType(e.target.value)}>
                <option value="handover_summary">交班摘要</option>
                <option value="line_analysis">线体问题分析</option>
                <option value="quality_suggest">台账质量建议</option>
              </select>
            </label>
            <label>AI 服务
              <select value={providerId} onChange={(e) => setProviderId(e.target.value)}>
                <option value="">默认（第一个启用的配置）</option>
                {enabledProviders.map((p) => <option key={p.id} value={p.id}>{p.display_name}（{p.model}）</option>)}
              </select>
            </label>
            <label>范围
              <select value={scope} onChange={(e) => setScope(e.target.value as 'filtered' | 'selected')}>
                <option value="filtered">当前筛选结果（{rows.length} 条）</option>
                <option value="selected" disabled={!selected}>{selected ? `仅选中记录（${selected.stationName ?? selected.stationNameSnapshot ?? selected.id.slice(0, 8)}）` : '未选中记录'}</option>
              </select>
            </label>
            <label><input type="checkbox" checked={includeOperator} onChange={(e) => setIncludeOperator(e.target.checked)} /> 发送记录人标签</label>
            <button className="rbtn primary" disabled={busy || recordsToSend.length === 0 || providers.length === 0} onClick={() => setConfirming(true)}>{busy ? '分析中…' : '生成摘要 / 分析'}</button>
          </div>
          {providers.length === 0 && <div className="muted small">请先在上方配置并启用一个 OpenAI 兼容的 AI 服务。</div>}
        </div>
      </div>

      {result && (
        <div className="pane mb8 ai-result">
          <div className="pane-header">
            AI 结果 · {result.provider} / {result.model} · {result.status === 'succeeded' ? '已通过校验' : '未通过或失败'}
            <Badge kind="open" >AI 生成，需人工复核</Badge>
          </div>
          <div className="pane-body">
            {result.error && <div className="notice error">{result.error}</div>}
            {result.parsed && (
              <>
                <div className="pre">{result.parsed.overview}</div>
                <h4>关键发现</h4>
                {(result.parsed.key_findings ?? []).map((f: any, i: number) => (
                  <div className="ai-item" key={i}>
                    <div>{f.text} <span className="muted">（{f.confidence === 'inferred' ? '推测' : '记录明确'}）</span></div>
                    <div>引用：{(f.record_ids ?? []).map((id: string) => <span key={id} className="rid" onClick={() => onOpenRecord(id)}> {id.slice(0, 8)} </span>)}</div>
                  </div>
                ))}
                <h4>未关闭事项</h4>
                {(result.parsed.open_items ?? []).length === 0 && <div className="muted small">无</div>}
                {(result.parsed.open_items ?? []).map((f: any, i: number) => (
                  <div className="ai-item" key={i}>
                    <div><span className="rid" onClick={() => onOpenRecord(f.record_id)}>{f.record_id.slice(0, 8)}</span> {f.summary}</div>
                    <div className="muted">建议跟进：{f.suggested_follow_up}</div>
                  </div>
                ))}
                <h4>台账质量建议</h4>
                {(result.parsed.data_quality ?? []).map((f: any, i: number) => (
                  <div className="ai-item" key={i}>
                    <div><span className="rid" onClick={() => openAndApplySuggestion(f)}>{f.record_id.slice(0, 8)}</span> {f.issue}</div>
                    <div className="muted">建议：{f.suggestion}</div>
                  </div>
                ))}
                {(result.parsed.insufficient_information ?? []).length > 0 && (
                  <><h4>信息不足</h4><div className="pre">{JSON.stringify(result.parsed.insufficient_information, null, 2)}</div></>
                )}
                <div className="small muted mt8">耗时 {result.duration_ms} ms · 记录数 {result.record_ids?.length ?? 0} · 运行编号 {result.run_id?.slice(0, 8)}</div>
              </>
            )}
            {!result.parsed && result.raw_text && <div className="pre">{result.raw_text}</div>}
          </div>
        </div>
      )}

      <div className="pane">
        <div className="pane-header">最近 AI 调用记录（ai_runs）</div>
        <div className="pane-body">
          <table className="data-table">
            <thead><tr><th>时间</th><th>任务</th><th>服务商/模型</th><th>状态</th><th>Token</th><th>发起人</th></tr></thead>
            <tbody>
              {runs.map((r) => (
                <tr key={r.id}>
                  <td>{fmtLocal(r.createdAt)}</td><td>{r.taskType}</td><td>{r.provider} / {r.model}</td>
                  <td><Badge kind={r.status === 'succeeded' ? 'closed' : r.status === 'failed' ? 'deleted' : 'open'}>{r.status}</Badge></td>
                  <td className="mono">{r.tokenUsage ?? '—'}</td><td>{r.createdBy}</td>
                </tr>
              ))}
              {runs.length === 0 && <tr><td colSpan={6} className="muted">暂无调用记录</td></tr>}
            </tbody>
          </table>
        </div>
      </div>

      {confirming && (
        <Modal title="确认发送范围" size="narrow" onClose={() => setConfirming(false)}
          footer={<><button className="rbtn" onClick={() => setConfirming(false)}>取消</button><button className="rbtn primary" onClick={runTask}>确认发送</button></>}>
          <div className="notice warn">点击“确认发送”表示确认将数据发送到所选 AI 服务商，数据可能离开厂内网络（如使用厂内兼容网关则不出局域网）。</div>
          <div className="kv"><span className="k">记录条数</span><span className="v">{recordsToSend.length}</span></div>
          <div className="kv"><span className="k">字段范围</span><span className="v">线体、工位、问题、分析、处理方式、状态、时间、记录ID{includeOperator ? '、记录人标签' : ''}</span></div>
          <div className="kv"><span className="k">服务商 / 模型</span><span className="v">{providerId ? providers.find((p) => p.id === providerId)?.display_name : (enabledProviders[0]?.display_name ?? '未配置')} / {providerId ? providers.find((p) => p.id === providerId)?.model : (enabledProviders[0]?.model ?? '')}</span></div>
          <div className="kv"><span className="k">照片</span><span className="v">本次不发送照片</span></div>
          <div className="small muted mt8">AI 结果只作为建议展示，不会自动写入台账字段；如需采纳，必须人工逐字段确认。</div>
        </Modal>
      )}

      {showProviderForm && (
        <Modal title={editingProvider ? '编辑 AI 服务配置' : '新增 AI 服务配置'} onClose={() => setShowProviderForm(false)}
          footer={<><button className="rbtn" onClick={() => setShowProviderForm(false)}>取消</button><button className="rbtn primary" onClick={saveProvider}>保存</button></>}>
          <div className="notice info">API Key 仅写入，保存在服务端并使用 Windows DPAPI 加密；不会返回浏览器、不写日志。</div>
          <div className="field-row">
            <div className="field"><label>显示名称</label><input type="text" value={form.display_name} onChange={(e) => setForm({ ...form, display_name: e.target.value })} /></div>
            <div className="field"><label>模型名</label><input type="text" value={form.model} onChange={(e) => setForm({ ...form, model: e.target.value })} /></div>
          </div>
          <div className="field"><label>Base URL（OpenAI 兼容 Chat Completions）</label><input type="text" value={form.base_url} onChange={(e) => setForm({ ...form, base_url: e.target.value })} placeholder="https://api.deepseek.com 或 https://api.openai.com/v1" /></div>
          <div className="field"><label>API Key {editingProvider ? '（留空表示不修改）' : ''}</label><input type="password" value={form.api_key} onChange={(e) => setForm({ ...form, api_key: e.target.value })} autoComplete="new-password" /></div>
          <div className="field-row">
            <div className="field"><label>超时（秒）</label><input type="number" value={form.timeout_seconds} onChange={(e) => setForm({ ...form, timeout_seconds: Number(e.target.value) })} /></div>
            <div className="field"><label>最大 token</label><input type="number" value={form.max_tokens} onChange={(e) => setForm({ ...form, max_tokens: Number(e.target.value) })} /></div>
          </div>
          <label><input type="checkbox" checked={form.enabled} onChange={(e) => setForm({ ...form, enabled: e.target.checked })} /> 启用此配置</label>
        </Modal>
      )}
    </div>
  );

  function openAndApplySuggestion(_f: any) {
    toast.push('AI 建议不会自动写入台账；请在台账中人工修改字段并保存，服务端会记录版本与审计。', 'info');
  }
}
