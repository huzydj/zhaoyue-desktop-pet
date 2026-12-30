// The Windows mirror only contains the service under review. Never load a real SDK.
import { registerHooks } from 'node:module';
registerHooks({
  resolve(specifier, context, next) {
    if (context.parentURL?.includes('/Server/') && /^\.\.\/\.\.\/plugins\/fish-soul-core\/lib\/(companion-metric|pending-shares)\.js$/.test(specifier)) {
      return { shortCircuit: true, format: 'module', url: new URL('../Server/' + specifier.split('/').pop(), import.meta.url).href };
    }
    if (specifier === './sdk.mjs' && context.parentURL.endsWith('/Server/service.mjs')) {
      return { shortCircuit: true, url: 'data:text/javascript,export function startSdk(){throw Error("No network in tests")}' };
    }
    return next(specifier, context);
  },
});
