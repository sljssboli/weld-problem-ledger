import React, { useEffect, useState } from 'react';
import { api, setCsrfToken, getCsrfToken } from './api';
import { ToastProvider, errMsg } from './components/common';
import { Workbench } from './components/Workbench';

type BootState = 'loading' | 'setup' | 'login' | 'ready' | 'error';

export default function App() {
  const [state, setState] = useState<BootState>('loading');
  const [error, setError] = useState<string | null>(null);
  const [serverName, setServerName] = useState('');
  const [password, setPassword] = useState('');
  const [password2, setPassword2] = useState('');
  const [serverNameInput, setServerNameInput] = useState('');
  const [busy, setBusy] = useState(false);

  const boot = async () => {
    try {
      const me = await api.get<{ logged_in: boolean; csrf_token: string; server_name: string }>('/api/admin/me');
      setCsrfToken(me.csrf_token);
      setServerName(me.server_name);
      setState('ready');
    } catch {
      try {
        const status = await api.get<{ admin_password_set: boolean; server_name: string }>('/api/admin/setup-status');
        setServerName(status.server_name);
        setServerNameInput(status.server_name);
        setState(status.admin_password_set ? 'login' : 'setup');
      } catch (e) {
        setError(errMsg(e));
        setState('error');
      }
    }
  };

  useEffect(() => { boot(); }, []);

  const doSetup = async () => {
    if (password.length < 8) { setError('管理员密码至少 8 位。'); return; }
    if (password !== password2) { setError('两次输入的密码不一致。'); return; }
    setBusy(true); setError(null);
    try {
      const res = await api.post<{ ok: boolean }>('/api/admin/setup', { admin_password: password, server_name: serverNameInput });
      void res;
      // 设置完成后已自动登录（Cookie 已下发），拉取 CSRF
      const me = await api.get<{ csrf_token: string; server_name: string }>('/api/admin/me');
      setCsrfToken(me.csrf_token);
      setServerName(me.server_name);
      setState('ready');
    } catch (e) { setError(errMsg(e)); } finally { setBusy(false); }
  };

  const doLogin = async () => {
    setBusy(true); setError(null);
    try {
      const res = await api.post<{ ok: boolean; csrf_token: string }>('/api/admin/login', { password });
      setCsrfToken(res.csrf_token);
      const me = await api.get<{ csrf_token: string; server_name: string }>('/api/admin/me');
      setCsrfToken(me.csrf_token);
      setServerName(me.server_name);
      setPassword('');
      setState('ready');
    } catch (e) { setError(errMsg(e)); setState('login'); } finally { setBusy(false); }
  };

  const doLogout = async () => {
    try { await api.post('/api/admin/logout', {}); } catch { /* ignore */ }
    setCsrfToken('');
    setState('login');
  };

  if (state === 'loading') {
    return <div className="login-page"><div className="login-card"><h1>焊装现场问题台账</h1><p>正在连接服务端…</p></div></div>;
  }

  if (state === 'error') {
    return (
      <div className="login-page">
        <div className="login-card">
          <h1>无法连接服务端</h1>
          <p>{error}</p>
          <button className="btn-primary" onClick={() => { setState('loading'); boot(); }}>重试</button>
        </div>
      </div>
    );
  }

  if (state === 'setup') {
    return (
      <div className="login-page">
        <div className="login-card">
          <h1>首次启动向导</h1>
          <p>设置管理员密码和服务端名称。密码使用 PBKDF2 强哈希保存；v1 只有一个管理员身份。</p>
          {error && <div className="notice error">{error}</div>}
          <div className="field">
            <label>服务端名称（手机扫描时显示）</label>
            <input type="text" value={serverNameInput} onChange={(e) => setServerNameInput(e.target.value)} />
          </div>
          <div className="field">
            <label>管理员密码（至少 8 位）</label>
            <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="new-password" />
          </div>
          <div className="field">
            <label>确认密码</label>
            <input type="password" value={password2} onChange={(e) => setPassword2(e.target.value)} autoComplete="new-password" onKeyDown={(e) => { if (e.key === 'Enter') doSetup(); }} />
          </div>
          <button className="btn-primary" onClick={doSetup} disabled={busy}>{busy ? '初始化中…' : '完成初始化并进入工作台'}</button>
          <p className="small muted" style={{ marginTop: 12 }}>首次启动还包含：检查数据目录可写、生成自签 HTTPS 证书（端口 17860）、初始化默认线体与班次规则。请在 Windows 防火墙放行 TCP 17860（专用网络）。</p>
        </div>
      </div>
    );
  }

  if (state === 'login') {
    return (
      <div className="login-page">
        <div className="login-card">
          <h1>焊装现场问题台账 · 管理端</h1>
          <p>服务端：{serverName}</p>
          {error && <div className="notice error">{error}</div>}
          <div className="field">
            <label>管理员密码</label>
            <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoFocus autoComplete="current-password" onKeyDown={(e) => { if (e.key === 'Enter') doLogin(); }} />
          </div>
          <button className="btn-primary" onClick={doLogin} disabled={busy}>{busy ? '登录中…' : '登录'}</button>
          <p className="small muted" style={{ marginTop: 12 }}>忘记密码：在托盘退出服务后，以命令 `ProblemLedger.exe --reset-password` 清除密码并重新进入首次启动向导（不提供在线找回）。</p>
        </div>
      </div>
    );
  }

  if (!getCsrfToken()) {
    return <div className="login-page"><div className="login-card"><h1>正在初始化会话…</h1></div></div>;
  }

  return (
    <ToastProvider>
      <Workbench serverName={serverName} onLogout={doLogout} />
    </ToastProvider>
  );
}
