import { coreAppIds } from '../ids';
import type { AppProps } from '../registry';
import { CoreSdkApp } from '../sdk/CoreSdkApp';
import { containersHost } from '../sdk/containers';
import { ContainersApp } from './ContainersApp';

/** The Containers app in a window: a core app on the SDK with the internal administrator calls (#523). Administrators only. */
export function ContainersWindow({ windowId }: AppProps) {
  return (
    <CoreSdkApp
      windowId={windowId}
      app={coreAppIds.containers}
      permissions={[]}
      internal={() => ({ extensions: containersHost(), close: () => undefined })}
      Component={ContainersApp}
    />
  );
}
