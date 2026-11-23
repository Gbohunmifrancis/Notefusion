/**
 * A resolve hook so the app's own TypeScript (mobile/src/lib, mobile/src/design) can be imported as it is:
 * Node strips the types itself, and this adds the `.ts` the app's extensionless relative imports leave off.
 */
export async function resolve(specifier, context, next) {
  try {
    return await next(specifier, context);
  } catch (err) {
    if ((specifier.startsWith("./") || specifier.startsWith("../")) && !/\.[cm]?[jt]s$/.test(specifier)) {
      return next(`${specifier}.ts`, context);
    }
    throw err;
  }
}
