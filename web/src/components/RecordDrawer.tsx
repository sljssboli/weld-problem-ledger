import React, { useState } from 'react';
import type { MasterData, Photo, RecordRow } from '../types';
import { fmtLocal, fromLocalInput, statusLabel, sourceLabel, toLocalInput, getCsrfToken } from '../api';
import { Badge } from './common';

export function RecordDrawer({
  row, master, dirty, onChange, onSave, onClose, onDelete, onRestore, onReclassify, onOpenPhoto, onRefresh
}: {
  row: RecordRow;
  master: MasterData | null;
  dirty: boolean;
  onChange: (patch: Partial<RecordRow>) => void;
  onSave: () => void;
  onClose: () => void;
  onDelete: () => void;
  onRestore: () => void;
  onReclassify: () => void;
  onOpenPhoto: () => void;
  onRefresh: (row: RecordRow) => void;
}) {
  const stations = (master?.stations ?? []).filter((s) => s.lineId === row.lineId && s.active);
  const photos = (row.photos ?? []).filter((p) => !p.deletedAt);
  const deleted = !!row.deletedAt;

  return (
    <div className="drawer">
      <div className="drawer-header">
        <strong>记录详情</strong>
        <Badge kind={row.status === 'closed' ? 'closed' : 'open'}>{statusLabel(row.status)}</Badge>
        {deleted && <Badge kind="deleted">已删除</Badge>}
        {row.classificationOverridden && <Badge kind="blue">重新归类</Badge>}
        {row.aiAssisted && <Badge kind="blue">AI 辅助</Badge>}
        <span className="grow" />
        <span className="small muted mono">v{row.version} · {row.id.slice(0, 8)}</span>
        <button className="close-x" onClick={onClose} title="关闭（Esc）">×</button>
      </div>
      <div className="drawer-body">
        {deleted && (
          <div className="notice warn">该记录已软删除：{fmtLocal(row.deletedAt)}，删除人 {row.deletedBy ?? ''}，原因：{row.deleteReason ?? ''}。报表默认不计入。</div>
        )}
        {dirty && <div className="notice warn">有未保存的修改，点击下方“保存”写入服务端（会校验版本号）。</div>}
        {row.classificationOverridden && <div className="notice info">已人工重新归类：{row.businessDate} / {row.shiftName}，原因：{row.overrideReason ?? ''}</div>}

        <div className="field-row">
          <div className="field">
            <label>业务日期（服务端计算）</label>
            <input type="text" value={row.businessDate ?? '—'} readOnly />
          </div>
          <div className="field">
            <label>班次（服务端计算）</label>
            <input type="text" value={row.shiftName ?? '—'} readOnly />
          </div>
        </div>

        <div className="field-row">
          <div className="field">
            <label>线体 *</label>
            <select value={row.lineId} disabled={deleted} onChange={(e) => {
              const lineId = e.target.value;
              const firstStation = (master?.stations ?? []).find((s) => s.lineId === lineId && s.active)?.id ?? row.stationId;
              onChange({ lineId, stationId: firstStation });
            }}>
              {(master?.lines ?? []).map((l) => <option key={l.id} value={l.id}>{l.name}{l.active ? '' : '（停用）'}</option>)}
            </select>
          </div>
          <div className="field">
            <label>工位 *</label>
            <select value={row.stationId} disabled={deleted} onChange={(e) => onChange({ stationId: e.target.value })}>
              {stations.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
              {!stations.some((s) => s.id === row.stationId) && row.stationId && <option value={row.stationId}>{row.stationNameSnapshot ?? row.stationId}（原工位）</option>}
            </select>
          </div>
        </div>

        <div className="field">
          <label>问题归属 *</label>
          <select value={row.ownershipId ?? ''} disabled={deleted} onChange={(e) => onChange({ ownershipId: e.target.value })}>
            <option value="">请选择问题归属</option>
            {(master?.ownership_options ?? []).filter((o) => o.active).map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
            {row.ownershipId && !(master?.ownership_options ?? []).some((o) => o.id === row.ownershipId) && (
              <option value={row.ownershipId}>{row.ownershipName ?? row.ownershipId}（原归属）</option>
            )}
          </select>
        </div>

        <div className="field">
          <label>问题 *（必填，保留换行）</label>
          <textarea value={row.problem} disabled={deleted} onChange={(e) => onChange({ problem: e.target.value })} rows={3} />
        </div>

        <div className="field-row">
          <div className="field">
            <label>发生开始时间 *</label>
            <input type="datetime-local" value={toLocalInput(row.occurredStart)} disabled={deleted} onChange={(e) => onChange({ occurredStart: fromLocalInput(e.target.value) ?? row.occurredStart })} />
          </div>
          <div className="field">
            <label>发生结束时间（进行中可留空）</label>
            <input type="datetime-local" value={toLocalInput(row.occurredEnd)} disabled={deleted} onChange={(e) => onChange({ occurredEnd: fromLocalInput(e.target.value) })} />
          </div>
        </div>

        <div className="field-row">
          <div className="field">
            <label>状态</label>
            <select value={row.status} disabled={deleted} onChange={(e) => onChange({ status: e.target.value as 'open' | 'closed' })}>
              <option value="open">进行中</option>
              <option value="closed">已完成</option>
            </select>
          </div>
          <div className="field">
            <label>记录人 / 设备标签</label>
            <input type="text" value={row.operatorLabel ?? ''} disabled={deleted} onChange={(e) => onChange({ operatorLabel: e.target.value })} />
          </div>
        </div>

        <div className="field">
          <label>简单分析（标记已完成时必填）</label>
          <textarea value={row.analysis} disabled={deleted} onChange={(e) => onChange({ analysis: e.target.value })} rows={3} />
        </div>

        <div className="field">
          <label>处理过程与解决方式（标记已完成时必填）</label>
          <textarea value={row.resolution} disabled={deleted} onChange={(e) => onChange({ resolution: e.target.value })} rows={3} />
        </div>

        <div className="field">
          <label>照片（{photos.length} 张；服务端只追加，不覆盖）</label>
          <PhotoStrip row={row} onOpenPhoto={onOpenPhoto} onRefresh={onRefresh} disabled={deleted} />
        </div>

        <div className="small muted">
          来源：{sourceLabel(row.source)} · 设备：{row.deviceName ?? '—'} · 创建：{fmtLocal(row.createdAtServer)} · 最近修改：{fmtLocal(row.updatedAtServer)}
        </div>
      </div>
      <div className="drawer-footer">
        {!deleted && <button className="rbtn primary" onClick={onSave} disabled={!dirty}>保存</button>}
        {!deleted && <button className="rbtn" onClick={onReclassify}>重新归类</button>}
        {deleted
          ? <button className="rbtn" onClick={onRestore}>恢复记录</button>
          : <button className="rbtn danger" onClick={onDelete}>删除</button>}
        <span className="grow" />
        <button className="rbtn" onClick={onClose}>关闭</button>
      </div>
    </div>
  );
}

function PhotoStrip({ row, onOpenPhoto, onRefresh, disabled }: { row: RecordRow; onOpenPhoto: () => void; onRefresh: (row: RecordRow) => void; disabled: boolean }) {
  const photos = (row.photos ?? []).filter((p) => !p.deletedAt);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);

  const upload = async (file: File) => {
    setBusy(true); setErr(null);
    try {
      const buf = await file.arrayBuffer();
      const digest = await crypto.subtle.digest('SHA-256', buf);
      const sha = Array.from(new Uint8Array(digest)).map((b) => b.toString(16).padStart(2, '0')).join('');
      const putRes = await fetch(`/api/admin/photos/${sha}`, { method: 'PUT', credentials: 'same-origin', headers: { 'Content-Type': 'application/octet-stream' }, body: buf });
      if (!putRes.ok) { const body = await putRes.json().catch(() => null); throw new Error(body?.error?.message ?? `照片上传失败 HTTP ${putRes.status}`); }
      const postRes = await fetch(`/api/admin/records/${row.id}/photos`, {
        method: 'POST', credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': getCsrfToken() },
        body: JSON.stringify({ expected_version: row.version, source: 'pc_import_photo', photos: [{ photo_id: crypto.randomUUID(), sha256: sha, captured_at: new Date().toISOString(), source: 'camera' }] })
      });
      if (!postRes.ok) { const body = await postRes.json().catch(() => null); throw new Error(body?.error?.message ?? `照片关联失败 HTTP ${postRes.status}`); }
      onRefresh(await postRes.json() as RecordRow);
    } catch (e) {
      setErr(e instanceof Error ? e.message : String(e));
    } finally { setBusy(false); }
  };

  const removePhoto = async (ph: Photo) => {
    if (!window.confirm('确定删除这张照片？删除会写审计日志，不能通过覆盖恢复。')) return;
    setBusy(true); setErr(null);
    try {
      const res = await fetch(`/api/admin/records/${row.id}/photos/${ph.id}`, {
        method: 'DELETE', credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': getCsrfToken() },
        body: JSON.stringify({ reason: '管理员删除照片' })
      });
      if (!res.ok) { const body = await res.json().catch(() => null); throw new Error(body?.error?.message ?? `删除失败 HTTP ${res.status}`); }
      onRefresh(await res.json() as RecordRow);
    } catch (e) {
      setErr(e instanceof Error ? e.message : String(e));
    } finally { setBusy(false); }
  };

  return (
    <div>
      <div className="thumbs">
        {photos.map((p) => (
          <div className="thumb" key={p.id} title={`${sourceLabel(p.source)} · ${fmtLocal(p.capturedAt)}`}>
            <img src={`/api/admin/photos/${p.sha256}?thumb=true`} alt="" onClick={onOpenPhoto} />
            {!disabled && <button className="del" onClick={() => removePhoto(p)} title="删除照片">×</button>}
          </div>
        ))}
        {photos.length === 0 && <span className="muted small">暂无照片</span>}
        {!disabled && (
          <label className="thumb" style={{ display: 'flex', alignItems: 'center', justifyContent: 'center', cursor: 'pointer', textAlign: 'center', lineHeight: 1.3 }}>
            <input type="file" accept="image/*" style={{ display: 'none' }} disabled={busy}
              onChange={(e) => { const f = e.target.files?.[0]; if (f) upload(f); e.target.value = ''; }} />
            <span className="small">{busy ? '处理中…' : '＋ 补录照片'}</span>
          </label>
        )}
      </div>
      {err && <div className="notice error mt8">{err}</div>}
      <div className="small muted mt8">点击照片可查看大图；PC 补录的照片会标记来源并写入审计。</div>
    </div>
  );
}
