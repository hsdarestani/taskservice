import type { ReactNode } from 'react';
import { AlertCircle, type LucideIcon } from 'lucide-react';

export function PageHeading({ title, context, description, actions }: {
  title: string; context?: string; description?: string; actions?: ReactNode;
}) {
  return <div className="workspace-heading ui-page-heading">
    <div>{context && <p className="eyebrow">{context}</p>}<h1>{title}</h1>
      {description && <p>{description}</p>}</div>
    {actions && <div className="ui-page-actions">{actions}</div>}
  </div>;
}

export type Metric = { label: string; value: string | number; icon: LucideIcon; tone?: 'blue' | 'green' | 'amber' | 'neutral' };

export function MetricStrip({ label, metrics }: { label: string; metrics: Metric[] }) {
  return <dl className="ui-metrics" aria-label={label}>{metrics.map(({ label, value, icon: Icon, tone = 'blue' }) =>
    <div key={label} data-tone={tone}>
      <span className="ui-metric-icon" aria-hidden="true"><Icon size={18}/></span>
      <dt>{label}</dt><dd>{value}</dd>
    </div>)}</dl>;
}

export function LoadingState({ label }: { label: string }) {
  return <div className="ui-loading" role="status">
    <span>{label}</span>
    <div aria-hidden="true"><i/><i/><i/></div>
  </div>;
}

export function ErrorState({ title, detail, action, onRetry }: {
  title: string; detail: string; action: string; onRetry: () => void;
}) {
  return <section className="ui-error" role="alert">
    <AlertCircle size={24} aria-hidden="true"/><h1>{title}</h1><p>{detail}</p>
    <button className="primary" type="button" onClick={onRetry}>{action}</button>
  </section>;
}
