import React, { useMemo, useState } from 'react';
import type { Line, MasterData, RecordRow, Station } from '../types';
import { api, fromLocalInput, ApiError, fmtLocal, statusLabel, getCsrfToken } from '../api';
import { Modal, useToast, errMsg } from './common';

export function RecordEditorModal({ initial, master, onClose, onSaved }: {
  initial: RecordRow | null;
  master: MasterData | null;
  onClose: () => void;
  onSaved: (row: RecordRow) => void;
}) {
  const toast = useToast();
  const isNew = !initial;
  const nowLocal = () => {
    const d = new Date();
    const pad = (n: number) => String(n).padStart(2, '0');
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
  };
  const firstLine = (master?.lines ?? [])[0];
  const [lineId, setLineId] = useState<string>(initial?.lineId ?? firstLine?.id ?? '');
  const [stationId, setStationId] = useState<string>(initial?.stationId ?? (master?.stations ?? []).find((s) => s.lineId === (firstLine?.id ?? ''))?.id ?? '');
  const [ownershipId, setOwnershipId] = useState<string>(initial?.ownershipId ?? '');
  const [problem, setProblem] = useState(initial?.problem ?? '');
  const [analysis, setAnalysis] = useState(initial?.analysis ?? '');
  const [resolution, setResolution] = useState(initial?.resolution ?? '');
  const [occurredStart, setOccurredStart] = useState(initial ? localInput(initial.occurredStart) : nowLocal());
  const [occurredEnd, setOccurredEnd] = useState(initial?.occurredEnd ? localInput(initial.occurredEnd) : '');
  const [status, setStatus] = useState<'open' | 'closed'>(initial?.status ?? 'open');
  const [operatorLabel, setOperatorLabel] = useState(initial?.operatorLabel ?? '管理员');
  const [photos, setPhotos] = useState<{ photo_id: string; sha256: string; captured_at: string | null; source: string }[]>(
    (initial?.photos ?? []).filter((p) => !p.deletedAt).map((p) => ({ photo_id: p.id, sha256: p.sha256, captured_at: p.capturedAt, source: p.source }))
  );
  const [uploading, setUploading] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({});

  const stations = useMemo(() => (master?.stations ?? []).filter((s) => s.lineId === lineId && s.active), [master, lineId]);

  const addPhoto = async (file: File) => {
    if (photos.length >= 4) { setError('每条记录最多 4 张照片。'); return; }
    setUploading(true); setError(null);
    try {
      const buf = await file.arrayBuffer();
      const digest = await crypto.subtle.digest('SHA-256', buf);
      const sha = Array.from(new Uint8Array(digest)).map((b) => b.toString(16).padStart(2, '0')).join('');
      const putRes = await fetch(`/api/admin/photos/${sha}`, { method: 'PUT', credentials: 'same-origin', headers: { 'Content-Type': 'application/octet-stream' }, body: buf });
      if (!putRes.ok) { const body = await putRes.json().catch(() => null); throw new Error(body?.error?.message ?? `照片上传失败 HTTP ${putRes.status}`); }
      setPhotos((prev) => [...prev, { photo_id: crypto.randomUUID(), sha256: sha, captured_at: new Date().toISOString(), source: 'camera' }]);
    } catch (e) {
      setError(errMsg(e));
    } finally { setUploading(false); }
  };

  const removePhoto = (id: string) => {
    setPhotos((prev) => prev.filter((p) => p.photo_id !== id));
  };

  const submit = async () => {
    setError(null);
    const localErrors: Record<string, string> = {};
    if (!problem.trim()) localErrors.problem = '请填写问题描述';
    if (!ownershipId) localErrors.ownership_id = '请选择问题归属';
    if (!occurredStart) localErrors.occurred_start = '请填写发生开始时间';
    if (occurredEnd && occurredStart && new Date(occurredEnd).getTime() < new Date(occurredStart).getTime()) {
      localErrors.occurred_end = '发生结束时间不得早于开始时间';
    }
    setFieldErrors(localErrors);
    if (Object.keys(localErrors).length > 0) { setError('请修正标红的字段后再保存。'); return; }

    setBusy(true);
    try {
      const body = {
        id: initial?.id ?? crypto.randomUUID(),
        expected_version: initial?.version ?? 0,
        line_id: lineId,
        station_id: stationId,
        ownership_id: ownershipId,
        problem,
        analysis,
        resolution,
        occurred_start: fromLocalInput(occurredStart),
        occurred_end: occurredEnd ? fromLocalInput(occurredEnd) : null,
        status,
        operator_label: operatorLabel,
        created_at_client: initial?.createdAtClient ?? new Date().toISOString(),
        photos,
        source: initial ? undefined : 'pc_manual',
        admin_reason: initial ? 'PC 端人工修改' : 'PC 端人工新增'
      };
      const saved = isNew
        ? await api.post<RecordRow>('/api/admin/records', body)
        : await api.put<RecordRow>(`/api/admin/records/${initial!.id}`, body);
      onSaved(saved);
    } catch (e) {
      if (e instanceof ApiError) {
        const details = (e.details ?? {}) as Record<string, unknown>;
        const fe = (details.field_errors ?? details) as Record<string, string>;
        if (fe && typeof fe === 'object' && !Array.isArray(fe)) {
          const clean: Record<string, string> = {};
          for (const [k, v] of Object.entries(fe)) if (typeof v === 'string') clean[k] = v;
          setFieldErrors(clean);
        }
        if (e.code === 'VERSION_CONFLICT') {
          setError(`版本冲突：该记录已被修改（服务端版本 v${(details as any).current_version ?? '?'}）。请关闭后刷新台账，再基于最新数据编辑。`);
        } else {
          setError(`${e.message}（${e.code}）`);
        }
      } else {
        setError(errMsg(e));
      }
    } finally { setBusy(false); }
  };

  return (
    <Modal
      title={initial ? `编辑记录 · ${initial.stationNameSnapshot ?? ''}` : '新增记录'}
      size="wide"
      onClose={onClose}
      footer={
        <>
          <span className="small muted grow" style={{ alignSelf: 'center' }}>{initial ? `版本 v${initial.version}` : '新记录将生成 UUID，版本 v1'}</span>
          <button className="rbtn" onClick={onClose}>取消</button>
          <button className="rbtn primary" onClick={submit} disabled={busy || uploading}>{busy ? '保存中…' : '保存'}</button>
        </>
      }
    >
      {error && <div className="notice error">{error}</div>}
      {initial?.classificationOverridden && <div className="notice info">该记录已人工重新归类（{initial.businessDate} / {initial.shiftName}），修改发生开始时间会清除覆盖标记并重新计算。</div>}
      <div className="field-row">
        <div className="field">
          <label>线体</label>
          <select value={lineId} onChange={(e) => {
            const next = e.target.value;
            setLineId(next);
            const first = (master?.stations ?? []).find((s) => s.lineId === next && s.active);
            setStationId(first?.id ?? '');
          }}>
            <option value="">请选择线体</option>
            {(master?.lines ?? []).map((l) => <option key={l.id} value={l.id}>{l.name}{l.active ? '' : '（停用）'}</option>)}
          </select>
          {fieldErrors.line_id && <span className="err">{fieldErrors.line_id}</span>}
        </div>
        <div className="field">
          <label>工位</label>
          <select value={stationId} onChange={(e) => setStationId(e.target.value)}>
            <option value="">请选择工位</option>
            {stations.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
            {initial && initial.stationId === stationId && !stations.some((s) => s.id === stationId) && <option value={stationId}>{initial.stationNameSnapshot ?? stationId}（原工位）</option>}
          </select>
          {fieldErrors.station_id && <span className="err">{fieldErrors.station_id}</span>}
        </div>
      </div>
      <div className="field">
        <label>问题归属 *</label>
        <select value={ownershipId} onChange={(e) => setOwnershipId(e.target.value)}>
          <option value="">请选择问题归属</option>
          {(master?.ownership_options ?? []).filter((o) => o.active).map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
          {initial?.ownershipId && initial.ownershipId === ownershipId && !(master?.ownership_options ?? []).some((o) => o.id === ownershipId) && (
            <option value={ownershipId}>{initial.ownershipName ?? ownershipId}（原归属）</option>
          )}
        </select>
        {fieldErrors.ownership_id && <span className="err">{fieldErrors.ownership_id}</span>}
      </div>
      <div className="field">
        <label>问题 *（必填，保留换行）</label>
        <textarea value={problem} onChange={(e) => setProblem(e.target.value)} rows={3} placeholder="描述现场问题，例如：夹具定位销异常，工件装入后偏位。" />
        {fieldErrors.problem && <span className="err">{fieldErrors.problem}</span>}
      </div>
      <div className="field-row">
        <div className="field">
          <label>发生开始时间 *</label>
          <input type="datetime-local" value={occurredStart} onChange={(e) => setOccurredStart(e.target.value)} />
          {fieldErrors.occurred_start && <span className="err">{fieldErrors.occurred_start}</span>}
        </div>
        <div className="field">
          <label>发生结束时间（可留空，之后可补齐）</label>
          <input type="datetime-local" value={occurredEnd} onChange={(e) => setOccurredEnd(e.target.value)} />
          {fieldErrors.occurred_end && <span className="err">{fieldErrors.occurred_end}</span>}
        </div>
      </div>
      <div className="field-row">
        <div className="field">
          <label>状态</label>
          <select value={status} onChange={(e) => setStatus(e.target.value as 'open' | 'closed')}>
            <option value="open">进行中（open）</option>
            <option value="closed">已完成（closed）</option>
          </select>
        </div>
        <div className="field">
          <label>记录人 / 设备标签</label>
          <input type="text" value={operatorLabel} onChange={(e) => setOperatorLabel(e.target.value)} />
        </div>
      </div>
      <div className="field">
        <label>简单分析</label>
        <textarea value={analysis} onChange={(e) => setAnalysis(e.target.value)} rows={3} />
        {fieldErrors.analysis && <span className="err">{fieldErrors.analysis}</span>}
      </div>
      <div className="field">
        <label>处理过程与解决方式</label>
        <textarea value={resolution} onChange={(e) => setResolution(e.target.value)} rows={3} />
        {fieldErrors.resolution && <span className="err">{fieldErrors.resolution}</span>}
      </div>
      <div className="field">
        <label>照片（选填，最多 4 张）</label>
        <div className="thumbs">
          {photos.map((p, i) => (
            <div className="thumb" key={p.photo_id}>
              <img src={`/api/admin/photos/${p.sha256}?thumb=true`} alt="" />
              <button className="del" onClick={() => removePhoto(p.photo_id)} title="移除">×</button>
              <span className="small" style={{ position: 'absolute', left: 2, bottom: 2, background: 'rgba(0,0,0,0.55)', color: '#fff', padding: '0 4px', borderRadius: 3 }}>{i + 1}</span>
            </div>
          ))}
          {photos.length < 4 && (
            <label className="thumb" style={{ display: 'flex', alignItems: 'center', justifyContent: 'center', cursor: 'pointer', textAlign: 'center' }}>
              <input type="file" accept="image/*" style={{ display: 'none' }} disabled={uploading}
                onChange={(e) => { const f = e.target.files?.[0]; if (f) addPhoto(f); e.target.value = ''; }} />
              <span className="small">{uploading ? '上传中…' : '＋ 添加照片'}</span>
            </label>
          )}
        </div>
        {fieldErrors.photos && <span className="err">{fieldErrors.photos}</span>}
        <span className="small muted">照片按 SHA-256 去重；相同内容只保存一份。</span>
      </div>
      {initial && (
        <div className="small muted">记录 ID：{initial.id} · 创建：{fmtLocal(initial.createdAtServer)} · 状态：{statusLabel(initial.status)}</div>
      )}
    </Modal>
  );

  function localInput(iso: string) {
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return '';
    const pad = (n: number) => String(n).padStart(2, '0');
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
  }
}
