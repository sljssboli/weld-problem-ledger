import React, { useEffect, useState } from 'react';
import type { AuditItem } from '../types';
import { api, buildQuery, fmtLocal } from '../api';
import { Modal, errMsg } from './common';

export function AuditModal({ onClose }: { onClose: () => void }) {
  const [entityType, setEntityType] = useState('');
  const [action, setAction] = useState('');
  const [entityId, setEntityId] = useState('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [page, setPage] = useState(1);
  const [total, setTotal] = useState(0);
  const [items, setItems] = useState<AuditItem[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [detail, setDetail] = useState<AuditItem | null>(null);

  const load = async (p = page) => {
    setError(null);
    try {
      const res = await api.get<{ total: number; items: AuditItem[] }>(`/api/admin/audit${buildQuery({ entity_type: entityType, action, entity_id: entityId, from: from ? `${from}T00:00:00+08:00` : undefined, to: to ? `${to}T23:59:59+08:00` : undefined, page: p, page_size: 50 })}`);
      setTotal(res.total);
      setItems(res.items);
      setPage(p);
    } catch (e) { setError(errMsg(e)); }
  };
  useEffect(() => { load(1); }, []);

  const pageCount = Math.max(1, Math.ceil(total / 50));

  return (
    <Modal title={`审计记录（只读）`} size="wide" onClose={onClose} footer={<button className="rbtn" onClick={onClose}>关闭</button>}>
      <div className="toolbar-row">
        <label>对象类型 <select value={entityType} onChange={(e) => setEntityType(e.target.value)}>
          <option value="">全部</option><option value="record">record</option><option value="device">device</option>
          <option value="master_data">master_data</option><option value="import">import</option><option value="ai_provider">ai_provider</option><option value="backup">backup</option><option value="pairing_code">pairing_code</option>
        </select></label>
        <input type="text" placeholder="操作类型（如 record.update）" value={action} onChange={(e) => setAction(e.target.value)} />
        <input type="text" placeholder="对象 ID" value={entityId} onChange={(e) => setEntityId(e.target.value)} />
        <label>从 <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} /></label>
        <label>到 <input type="date" value={to} onChange={(e) => setTo(e.target.value)} /></label>
        <button className="rbtn primary" onClick={() => load(1)}>查询</button>
      </div>
      {error && <div className="notice error">{error}</div>}
      <div className="small muted mb8">共 {total} 条，审计日志不提供修改/删除接口</div>
      <table className="data-table">
        <thead><tr><th>时间</th><th>操作人</th><th>动作</th><th>对象</th><th>对象 ID</th><th>原因</th></tr></thead>
        <tbody>
          {items.map((it) => (
            <tr key={it.id} className="clickable" onClick={() => setDetail(it)}>
              <td>{fmtLocal(it.createdAt)}</td>
              <td>{it.actorId ?? it.actorType}</td>
              <td>{it.action}</td>
              <td>{it.entityType}</td>
              <td className="mono">{it.entityId ?? '—'}</td>
              <td>{it.reason ?? ''}</td>
            </tr>
          ))}
          {items.length === 0 && <tr><td colSpan={6} className="muted">没有匹配的审计记录</td></tr>}
        </tbody>
      </table>
      <div className="gap8 mt8">
        <button className="rbtn" disabled={page <= 1} onClick={() => load(page - 1)}>上一页</button>
        <span className="small muted">第 {page} / {pageCount} 页</span>
        <button className="rbtn" disabled={page >= pageCount} onClick={() => load(page + 1)}>下一页</button>
      </div>
      {detail && (
        <div className="mt8">
          <h3>审计详情</h3>
          <div className="pre">{JSON.stringify({ before: safeParse(detail.beforeJson), after: safeParse(detail.afterJson) }, null, 2)}</div>
        </div>
      )}
    </Modal>
  );
}

function safeParse(s: string | null) {
  if (!s) return null;
  try { return JSON.parse(s); } catch { return s; }
}
