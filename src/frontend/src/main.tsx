import React from 'react';
import { createRoot } from 'react-dom/client';
import './style.css';

type Dashboard = { totalWorkflows: number; activeWorkflows: number; totalExecutions: number; successfulExecutions: number; pendingApprovals: number; recentActivity: { id: string; workflowName: string; status: string; occurredAt: string }[] };
type Organisation = { id: string; name: string; slug: string; role: string };
type Workflow = { id: string; name: string; description: string; status: string; currentVersion: number; createdAt?: string; updatedAt?: string };
const navigation = [
  { label: 'Overview', icon: '◫' }, { label: 'Workflows', icon: '◇' }, { label: 'Executions', icon: '◷' },
  { label: 'Approvals', icon: '✓' }, { label: 'Integrations', icon: '⤴' }, { label: 'Templates', icon: '▦' },
];
const emptyDashboard: Dashboard = { totalWorkflows: 0, activeWorkflows: 0, totalExecutions: 0, successfulExecutions: 0, pendingApprovals: 0, recentActivity: [] };

function App() {
  const [auth, setAuth] = React.useState<'checking' | 'signed-in' | 'signed-out'>('checking');
  const [authMode, setAuthMode] = React.useState<'login' | 'register'>('register');
  const [authError, setAuthError] = React.useState('');
  const [csrf, setCsrf] = React.useState('');
  const [userName, setUserName] = React.useState('');
  const [organisations, setOrganisations] = React.useState<Organisation[]>([]);
  const [organisationId, setOrganisationId] = React.useState('');
  const [active, setActive] = React.useState('Overview');
  const [dashboard, setDashboard] = React.useState<Dashboard>(emptyDashboard);
  const [apiState, setApiState] = React.useState<'loading' | 'connected' | 'offline'>('loading');
  const [query, setQuery] = React.useState('');
  const [showCreate, setShowCreate] = React.useState(false);
  const [workflowName, setWorkflowName] = React.useState('');
  const [workflows, setWorkflows] = React.useState<Workflow[]>([]);
  const [workflowError, setWorkflowError] = React.useState('');
  const [workflowBusy, setWorkflowBusy] = React.useState(false);

  React.useEffect(() => {
    if (auth !== 'signed-in') return;
    let alive = true;
    fetch('/api/dashboard', { credentials: 'include' }).then(async response => {
      if (!response.ok) throw new Error('API unavailable');
      return await response.json() as Dashboard;
    }).then(data => { if (alive) { setDashboard(data); setApiState('connected'); } })
      .catch(() => { if (alive) setApiState('offline'); });
    return () => { alive = false; };
  }, [auth]);

  React.useEffect(() => {
    if (auth !== 'signed-in') return;
    fetch('/api/organisations', { credentials: 'include' }).then(async response => { if (!response.ok) throw new Error('Could not load organisations'); return await response.json() as Organisation[]; })
      .then(rows => { setOrganisations(rows); setOrganisationId(current => rows.some(x => x.id === current) ? current : rows[0]?.id ?? ''); })
      .catch(error => setWorkflowError(error.message));
  }, [auth]);

  React.useEffect(() => {
    if (auth !== 'signed-in' || !organisationId) return;
    fetch(`/api/organisations/${organisationId}/workflows`, { credentials: 'include' })
      .then(async response => { if (!response.ok) throw new Error(response.status === 403 ? 'Your role cannot view workflows.' : 'Could not load workflows.'); return await response.json() as Workflow[]; })
      .then(setWorkflows).catch(error => setWorkflowError(error.message));
  }, [auth, organisationId]);

  React.useEffect(() => {
    let alive = true;
    fetch('/api/auth/csrf', { credentials: 'include' }).then(r => r.json()).then(data => { if (alive) setCsrf(data.token); }).catch(() => {});
    fetch('/api/auth/me', { credentials: 'include' }).then(async response => { if (!response.ok) throw new Error(); return response.json(); })
      .then(data => { if (alive) { setUserName(data.displayName); setAuth('signed-in'); } })
      .catch(() => { if (alive) setAuth('signed-out'); });
    return () => { alive = false; };
  }, []);

  async function submitAuth(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault(); setAuthError('');
    const form = new FormData(event.currentTarget);
    const payload = { email: String(form.get('email') || ''), password: String(form.get('password') || ''), displayName: String(form.get('displayName') || ''), organisationName: String(form.get('organisationName') || '') };
    try {
      const response = await fetch(`/api/auth/${authMode}`, { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf }, body: JSON.stringify(payload) });
      if (!response.ok) { const body = await response.json().catch(() => ({})); throw new Error(body.error || Object.values(body.errors || {}).flat().join(' ') || 'Unable to sign in. Check your details and try again.'); }
      const body = await response.json(); setUserName(body.user.displayName); setAuth('signed-in');
    } catch (error) { setAuthError(error instanceof Error ? error.message : 'The API is unavailable. Start the backend and try again.'); }
  }

  async function createDraft(event: React.FormEvent) {
    event.preventDefault();
    const name = workflowName.trim();
    if (!name || !organisationId) return;
    setWorkflowBusy(true); setWorkflowError('');
    try {
      const response = await fetch(`/api/organisations/${organisationId}/workflows`, { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf }, body: JSON.stringify({ name, description: '' }) });
      if (!response.ok) { const body = await response.json().catch(() => ({})); throw new Error(body.error || Object.values(body.errors || {}).flat().join(' ') || 'Could not create workflow.'); }
      const created = await response.json() as Workflow; setWorkflows(rows => [created, ...rows]); setWorkflowName(''); setShowCreate(false); setActive('Workflows');
    } catch (error) { setWorkflowError(error instanceof Error ? error.message : 'Could not create workflow.'); }
    finally { setWorkflowBusy(false); }
  }

  const stats = [
    { label: 'Total workflows', value: dashboard.totalWorkflows + workflows.length, icon: '◇', tone: 'blue', note: 'Across this workspace' },
    { label: 'Active workflows', value: dashboard.activeWorkflows, icon: '↗', tone: 'green', note: 'Currently enabled' },
    { label: 'Executions this month', value: dashboard.totalExecutions, icon: '◷', tone: 'purple', note: `${dashboard.successfulExecutions} successful` },
    { label: 'Awaiting approval', value: dashboard.pendingApprovals, icon: '✓', tone: 'orange', note: 'Need your attention' },
  ];

  if (auth === 'checking') return <div className="auth-screen"><div className="auth-card"><div className="brand"><span className="brand-mark">F</span><span>FlowPilot</span></div><p>Checking your session…</p></div></div>;
  if (auth === 'signed-out') return <div className="auth-screen"><form className="auth-card" onSubmit={submitAuth}><div className="brand"><span className="brand-mark">F</span><span>FlowPilot</span></div><div className="auth-copy"><h1>{authMode === 'register' ? 'Create your workspace' : 'Welcome back'}</h1><p>{authMode === 'register' ? 'Start organising your business automations.' : 'Sign in to continue to your workspace.'}</p></div>{authMode === 'register' && <><label htmlFor="displayName">Your name</label><input id="displayName" name="displayName" required autoComplete="name"/><label htmlFor="orgName">Organisation</label><input id="orgName" name="organisationName" required autoComplete="organization"/></>}<label htmlFor="email">Email address</label><input id="email" name="email" type="email" required autoComplete="email"/><label htmlFor="password">Password</label><input id="password" name="password" type="password" required minLength={authMode === 'register' ? 12 : 1} autoComplete={authMode === 'register' ? 'new-password' : 'current-password'}/>{authError && <div className="auth-error" role="alert">{authError}</div>}<button className="primary auth-submit">{authMode === 'register' ? 'Create account' : 'Sign in'}</button><p className="auth-switch">{authMode === 'register' ? 'Already have an account?' : 'New to FlowPilot?'} <button type="button" onClick={() => { setAuthMode(authMode === 'register' ? 'login' : 'register'); setAuthError(''); }}>{authMode === 'register' ? 'Sign in' : 'Create an account'}</button></p></form></div>;
  return <div className="app-shell">
    <aside className="sidebar"><a className="brand" href="#overview" onClick={() => setActive('Overview')}><span className="brand-mark">F</span><span>FlowPilot</span></a>
      <label className="workspace"><span className="workspace-icon">{organisations.find(x => x.id === organisationId)?.name.slice(0,1).toUpperCase() ?? 'W'}</span><span className="workspace-copy"><b>{organisations.find(x => x.id === organisationId)?.name ?? 'Loading workspace'}</b><small>{organisations.find(x => x.id === organisationId)?.role ?? ''}</small></span><select className="workspace-select" aria-label="Switch organisation" value={organisationId} onChange={event => setOrganisationId(event.target.value)}>{organisations.map(org => <option key={org.id} value={org.id}>{org.name}</option>)}</select></label>
      <div className="nav-label">WORKSPACE</div><nav aria-label="Workspace navigation">{navigation.map(item => <button key={item.label} className={active === item.label ? 'nav-item selected' : 'nav-item'} aria-current={active === item.label ? 'page' : undefined} onClick={() => setActive(item.label)}><span className="nav-icon">{item.icon}</span>{item.label}</button>)}</nav>
      <div className="sidebar-bottom"><button className={active === 'Settings' ? 'nav-item selected' : 'nav-item'} onClick={() => setActive('Settings')}><span className="nav-icon">⚙</span>Settings</button><div className="profile"><div className="avatar">{userName.slice(0,2).toUpperCase()}</div><div><b>{userName}</b><small>Workspace owner</small></div><button className="more" aria-label="Sign out" onClick={async () => { const result = await fetch('/api/auth/logout', { method:'POST', credentials:'include', headers:{'X-CSRF-TOKEN':csrf} }); if(result.ok) setAuth('signed-out'); }}>↪</button></div></div>
    </aside>
    <main className="main"><header className="topbar"><div className="crumb">Workspace <span>/</span> <b>{active}</b></div><div className="top-actions"><span className={'api-pill '+apiState}><i />{apiState === 'connected' ? 'API connected' : apiState === 'loading' ? 'Connecting' : 'API offline'}</span><button className="icon-button" aria-label="Help">?</button><button className="icon-button" aria-label="Notifications">♧</button><div className="avatar small">JD</div></div></header>
    {active === 'Overview' ? <DashboardPage stats={stats} dashboard={dashboard} onNavigate={setActive} onCreate={() => setShowCreate(true)} /> : <SectionPage name={active} query={query} onQuery={setQuery} workflows={workflows} organisationId={organisationId} csrf={csrf} onWorkflows={setWorkflows} onError={setWorkflowError} error={workflowError} onCreate={() => setShowCreate(true)} />}
    </main>
    {showCreate && <div className="modal-backdrop" onMouseDown={event => { if (event.target === event.currentTarget) setShowCreate(false); }}><form className="modal" onSubmit={createDraft}><button type="button" className="modal-close" aria-label="Close" onClick={() => setShowCreate(false)}>×</button><div className="modal-symbol">◇</div><h2>Name your workflow</h2><p>This creates a saved workflow draft in {organisations.find(x => x.id === organisationId)?.name ?? 'your workspace'}.</p><label htmlFor="workflow-name">Workflow name</label><input autoFocus id="workflow-name" value={workflowName} onChange={event => setWorkflowName(event.target.value)} placeholder="e.g. Invoice intake" maxLength={120}/>{workflowError && <div className="auth-error" role="alert">{workflowError}</div>}<div className="modal-actions"><button type="button" className="secondary" onClick={() => setShowCreate(false)}>Cancel</button><button className="primary" disabled={!workflowName.trim() || workflowBusy}>{workflowBusy ? 'Saving…' : 'Create draft'}</button></div></form></div>}
  </div>;
}

function DashboardPage({ stats, dashboard, onNavigate, onCreate }: { stats: {label:string;value:number;icon:string;tone:string;note:string}[]; dashboard: Dashboard; onNavigate:(name:string)=>void; onCreate:()=>void }) {
  const now = new Intl.DateTimeFormat('en', { weekday: 'long', month: 'long', day: 'numeric' }).format(new Date());
  return <section className="content"><div className="welcome-row"><div><div className="eyebrow">{now.toUpperCase()}</div><h1>Good morning, Jane <span>✦</span></h1><p>Here’s what’s happening with your automations today.</p></div><button className="primary" onClick={onCreate}><span>＋</span> Create workflow</button></div>
    <div className="metrics">{stats.map(item => <article className="metric" key={item.label}><div className="metric-head"><span>{item.label}</span><span className={'metric-icon '+item.tone}>{item.icon}</span></div><strong>{item.value}</strong><small className="muted">{item.note}</small></article>)}</div>
    <div className="section-grid"><article className="panel activity"><div className="panel-head"><div><h2>Recent activity</h2><p>Keep an eye on your latest workflow runs.</p></div><button className="text-button" onClick={() => onNavigate('Executions')}>View all <span>→</span></button></div>{dashboard.recentActivity.length ? <div className="activity-list">{dashboard.recentActivity.map(row => <div className="activity-row" key={row.id}><span className="activity-dot"/><div><b>{row.workflowName}</b><small>{new Date(row.occurredAt).toLocaleString()}</small></div><span className={'status '+row.status.toLowerCase()}>{row.status}</span></div>)}</div> : <div className="empty-activity"><div className="empty-icon">◷</div><b>No activity yet</b><p>When your workflows run, their activity will show up here.</p><button className="secondary" onClick={() => onNavigate('Workflows')}>Explore workflows</button></div>}</article>
    <article className="panel quick"><div className="panel-head"><div><h2>Get started</h2><p>Your first steps with FlowPilot.</p></div></div><div className="checklist"><div className="step"><span className="step-number done">✓</span><div><b>Create your workspace</b><small>Your workspace is ready to go.</small></div></div><div className="step"><span className="step-number">2</span><div><b>Connect an app</b><small>Link the tools your team already uses.</small></div><button aria-label="Go to integrations" onClick={() => onNavigate('Integrations')}>→</button></div><div className="step"><span className="step-number">3</span><div><b>Build your first workflow</b><small>Automate a task you do every day.</small></div><button aria-label="Create a workflow" onClick={onCreate}>→</button></div></div><button className="learn" onClick={() => onNavigate('Templates')}>Browse templates <span>↗</span></button></article></div>
    <div className="bottom-note"><span>✦</span> Start small. Automate the busywork. Get back to what matters.</div>
  </section>;
}

function SectionPage({ name, query, onQuery, workflows, organisationId, csrf, onWorkflows, onError, error, onCreate }: { name:string;query:string;onQuery:(value:string)=>void;workflows:Workflow[];organisationId:string;csrf:string;onWorkflows:(rows:Workflow[])=>void;onError:(message:string)=>void;error:string;onCreate:()=>void }) {
  const [selected, setSelected] = React.useState<Workflow | null>(null);
  const [definition, setDefinition] = React.useState('');
  const [busyId, setBusyId] = React.useState('');
  const [result, setResult] = React.useState('');
  const descriptions: Record<string,string> = { Workflows:'Build, organise and monitor your business automations.', Executions:'Review workflow runs, statuses and results.', Approvals:'Review tasks waiting for your decision.', Integrations:'Connect the apps your workflows use.', Templates:'Start faster with a reusable workflow template.', Settings:'Manage your workspace preferences.' };
  const filtered = workflows.filter(value => value.name.toLowerCase().includes(query.toLowerCase()));
  async function refresh() { const response = await fetch(`/api/organisations/${organisationId}/workflows`, { credentials:'include' }); if (!response.ok) throw new Error('Could not refresh workflows.'); onWorkflows(await response.json()); }
  async function workflowAction(workflow: Workflow, action: 'publish'|'deactivate'|'execute') {
    setBusyId(workflow.id); onError(''); setResult('');
    try { const response = await fetch(`/api/organisations/${organisationId}/workflows/${workflow.id}/${action}`, { method:'POST', credentials:'include', headers:{'X-CSRF-TOKEN':csrf,'Content-Type':'application/json'}, body:action==='execute'?JSON.stringify({input:{}}):'{}' }); const body = await response.json().catch(()=>({})); if (!response.ok) throw new Error(body.error || body.title || 'Action failed.'); if (action==='execute') setResult(`Run ${body.id} finished: ${body.status}. Output ${JSON.stringify(body.output)}.`); await refresh(); }
    catch (e) { onError(e instanceof Error ? e.message : 'Action failed.'); } finally { setBusyId(''); }
  }
  async function openEditor(workflow: Workflow) {
    setBusyId(workflow.id); onError('');
    try { const response = await fetch(`/api/organisations/${organisationId}/workflows/${workflow.id}`, { credentials:'include' }); if (!response.ok) throw new Error('Could not load workflow.'); const body = await response.json(); setSelected(workflow); setDefinition(JSON.stringify(body.definition,null,2)); }
    catch (e) { onError(e instanceof Error ? e.message : 'Could not load workflow.'); } finally { setBusyId(''); }
  }
  async function saveDefinition(event: React.FormEvent) {
    event.preventDefault(); if (!selected) return; setBusyId(selected.id); onError('');
    try { const parsed = JSON.parse(definition); const response = await fetch(`/api/organisations/${organisationId}/workflows/${selected.id}`, { method:'PUT', credentials:'include', headers:{'Content-Type':'application/json','X-CSRF-TOKEN':csrf}, body:JSON.stringify({name:selected.name,description:selected.description,definition:parsed}) }); const body=await response.json().catch(()=>({})); if (!response.ok) throw new Error(body.error || body.title || Object.values(body.errors||{}).flat().join(' ') || 'Could not save definition.'); await refresh(); setSelected(null); }
    catch (e) { onError(e instanceof Error ? e.message : 'Invalid workflow definition JSON.'); } finally { setBusyId(''); }
  }
  return <section className="content"><div className="page-heading"><div><div className="eyebrow">WORKSPACE</div><h1>{name}</h1><p>{descriptions[name] ?? 'Manage your FlowPilot workspace.'}</p></div>{name === 'Workflows' && <button className="primary" onClick={onCreate}><span>＋</span> Create workflow</button>}</div>
    {error && <div className="auth-error section-error" role="alert">{error}</div>}{result && <div className="run-result" role="status">{result}</div>}
    {name === 'Workflows' ? <><div className="toolbar"><label className="search"><span>⌕</span><input value={query} onChange={event => onQuery(event.target.value)} placeholder="Search workflows" aria-label="Search workflows"/></label></div><div className="table-wrap"><table><thead><tr><th>WORKFLOW</th><th>STATUS</th><th>VERSION</th><th>UPDATED</th><th>ACTIONS</th></tr></thead><tbody>{filtered.map(workflow => <tr key={workflow.id}><td><span className="table-symbol">◇</span><b>{workflow.name}</b><small>{workflow.description || 'No description'}</small></td><td><span className={'badge '+workflow.status.toLowerCase()}>{workflow.status}</span></td><td>v{workflow.currentVersion}</td><td className="subtle">{workflow.updatedAt ? new Date(workflow.updatedAt).toLocaleDateString() : '—'}</td><td className="actions-cell"><button className="table-action" disabled={!!busyId} onClick={() => openEditor(workflow)}>Edit</button>{workflow.status==='Active' ? <button className="table-action" disabled={!!busyId} onClick={() => workflowAction(workflow,'deactivate')}>Pause</button> : <button className="table-action" disabled={!!busyId} onClick={() => workflowAction(workflow,'publish')}>Publish</button>}{workflow.status==='Active' && <button className="table-action run" disabled={!!busyId} onClick={() => workflowAction(workflow,'execute')}>Run</button>}</td></tr>)}</tbody></table>{filtered.length === 0 && <div className="table-empty"><div className="empty-icon">◇</div><h3>{query ? 'No matching workflows' : 'No workflows yet'}</h3><p>{query ? 'Try another search.' : 'Create your first draft and start planning an automation.'}</p>{!query && <button className="secondary" onClick={onCreate}>Create workflow</button>}</div>}</div></> : <div className="coming-panel"><div className="coming-icon">{navigation.find(item => item.label === name)?.icon ?? '⚙'}</div><h2>{name === 'Integrations' ? 'No apps connected' : name === 'Approvals' ? 'Nothing needs your approval' : name === 'Executions' ? 'No executions to show' : name === 'Templates' ? 'Template library is getting ready' : 'Workspace settings'}</h2><p>{name === 'Integrations' ? 'Connect an app when integrations are available for this workspace.' : name === 'Approvals' ? 'Approval requests will appear here when a workflow needs your decision.' : name === 'Executions' ? 'Workflow run history will appear here once workflows can execute.' : name === 'Templates' ? 'Reusable workflow templates will appear here.' : 'Workspace preferences will be available as workspace management is built.'}</p></div>}
    {selected && <div className="modal-backdrop"><form className="modal editor-modal" onSubmit={saveDefinition}><button type="button" className="modal-close" onClick={()=>setSelected(null)}>×</button><div className="modal-symbol">◇</div><h2>Edit workflow definition</h2><p>Versioned JSON definition. Supported node types: trigger.manual, data.set, logic.condition, action.log.</p><textarea className="definition-editor" spellCheck={false} value={definition} onChange={event=>setDefinition(event.target.value)} aria-label="Workflow definition JSON"/><div className="modal-actions"><button type="button" className="secondary" onClick={()=>setSelected(null)}>Cancel</button><button className="primary" disabled={!!busyId}>{busyId?'Saving…':'Save new version'}</button></div></form></div>}
  </section>;
}

createRoot(document.getElementById('root')!).render(<React.StrictMode><App /></React.StrictMode>);
