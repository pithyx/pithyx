using System.Collections.Frozen;
using System.Net;
using System.Reflection;

namespace Pithyx.Daemon.Errors;

/// <summary>
/// Every error code the API can return. Codes are part of the stable API contract: never rename or remove one
/// without a major version. Each code needs an English text in <c>i18n/en/errors.json</c>.
/// </summary>
public static class ErrorCodes
{
    /// <summary>An install, update or removal of the app is running already; <c>params.id</c> names the app.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AppAppBusy = "app.app.busy";

    /// <summary>No app with this id is installed; <c>params.id</c> is the id asked for.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string AppAppNotFound = "app.app.not_found";

    /// <summary>The app has no version before its last update to go back to; <c>params.id</c> names the app.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AppAppNoPrevious = "app.app.no_previous";

    /// <summary>
    /// The app has no backend endpoint of this name in its manifest (<c>backend.endpoints</c>), or no backend at all;
    /// <c>params.endpoint</c> is the name asked for.
    /// </summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string AppBackendEndpointUnknown = "app.backend.endpoint_unknown";

    /// <summary>The app declares no backend, so there is nothing a backend token could reach.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string AppBackendMissing = "app.backend.missing";

    /// <summary>
    /// The app's backend did not start: <c>docker compose up --wait</c> failed or a service did not become healthy in time.
    /// <c>params.exitCode</c> is Compose's exit code; the app's log has the containers' output.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string AppBackendStartFailed = "app.backend.start_failed";

    /// <summary>
    /// A storage request the backend needs is not ready: <c>params.storage</c> names it, <c>params.reason</c> is
    /// <c>unmapped</c> (a required request has no folder) or <c>unavailable</c> (its shared folder's pool is missing or locked).
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AppBackendStorageUnavailable = "app.backend.storage_unavailable";

    /// <summary>
    /// The app's backend is not running or does not answer, so the proxy has nowhere to send the request; the app may
    /// try again later.
    /// </summary>
    [ErrorStatus(HttpStatusCode.ServiceUnavailable)]
    public const string AppBackendUnavailable = "app.backend.unavailable";

    /// <summary>
    /// The package declares a backend (containers) and this box installs apps with a frontend only. Pithyx 0.1 runs
    /// backends (A14) and no longer answers with it; the code stays, as every published code does.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppBackendUnsupported = "app.backend.unsupported";

    /// <summary>
    /// A key of the app's Compose file is not in the allowlist (<c>sdk/schema/compose.v1.rules.json</c>), either unknown or
    /// one the box sets itself (<c>ports</c>, <c>networks</c>, <c>user</c>, <c>restart</c>, <c>logging</c>, limits);
    /// <c>params.path</c> is its JSON Pointer, <c>params.key</c> the key.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppComposeKeyUnsupported = "app.compose.key_unsupported";

    /// <summary>
    /// A name refers to something that is not declared: a volume missing from the Compose file's top-level
    /// <c>volumes</c>, a service in <c>depends_on</c>, a service of the manifest's <c>backend.endpoints</c>,
    /// <c>backend.network.services</c> or <c>storage[].services</c> missing from the Compose file, or a volume of
    /// <c>backend.backup.exclude</c> it does not declare; <c>params.path</c> is the reference (in the Compose file for
    /// <c>/services/...</c>, in the manifest for <c>/backend/...</c> and <c>/storage/...</c>), <c>params.name</c> the name.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppComposeReferenceUnknown = "app.compose.reference_unknown";

    /// <summary>
    /// The Compose file uses a key that needs an elevated right the manifest's <c>permissions</c> do not declare
    /// (<c>devices</c>, <c>cap_add</c>, <c>network_mode: host</c>, <c>pid: host</c>); <c>params.path</c> is the use,
    /// <c>params.right</c> the right it needs.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppComposeRightMissing = "app.compose.right_missing";

    /// <summary>
    /// The manifest declares an elevated right the Compose file never uses; <c>params.path</c> is the right in the
    /// manifest, <c>params.right</c> the right. Rights are checked in both directions, so an app holds no right it does
    /// not need.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppComposeRightUnused = "app.compose.right_unused";

    /// <summary>
    /// A storage request of the manifest and the Compose file disagree; <c>params.storage</c> is the storage id,
    /// <c>params.path</c> the place and <c>params.reason</c> one of <c>not_mounted</c> (a service listed in
    /// <c>storage[].services</c> does not mount the volume), <c>not_listed</c> (a service mounts it without being listed) or
    /// <c>read_only</c> (storage with <c>access: read</c> is mounted without <c>:ro</c>).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppComposeStorageMismatch = "app.compose.storage_mismatch";

    /// <summary>
    /// A value of the app's Compose file is refused; <c>params.path</c> is its JSON Pointer and <c>params.reason</c> one of
    /// <c>required</c>, <c>type</c>, <c>format</c>, <c>range</c>, <c>unpinned</c> (an image without <c>@sha256:</c>),
    /// <c>interpolation</c> (a <c>$</c> that is not <c>$$</c>), <c>no_value</c> (an environment variable without a value,
    /// which Compose would take from the box), <c>duplicate</c>, <c>reserved</c> (a label under <c>com.pithyx</c> or
    /// <c>com.docker</c>, or a mount on <c>/</c>, <c>/proc</c>, <c>/sys</c> or <c>/dev</c>), <c>host_path</c> (a bind
    /// mount of a host path), <c>anonymous</c> (a volume without a name) or <c>cycle</c> (in <c>depends_on</c>).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppComposeValueInvalid = "app.compose.value_invalid";

    /// <summary>
    /// The app's Compose file is not YAML the box reads; <c>params.reason</c> says why: <c>too_large</c> (over 64 KB),
    /// <c>not_utf8</c>, <c>character</c> (a tab, a byte order mark or another character YAML parsers disagree about),
    /// <c>syntax</c>, <c>documents</c> (not exactly one document), <c>too_deep</c>, <c>directive</c>, <c>anchor</c>
    /// (anchors and aliases), <c>tag</c>, <c>duplicate_key</c>, <c>merge_key</c> or <c>key_not_string</c>, the last three
    /// with <c>params.path</c>.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppComposeYamlInvalid = "app.compose.yaml_invalid";

    /// <summary>
    /// The manifest asks for an elevated right this version of Pithyx does not grant (D311): <c>docker.socket</c>,
    /// <c>host.full</c>, a blocked capability or a blocked device node; <c>params.right</c> names it. When the Compose file
    /// needs it (<c>privileged</c>, a mount of the Docker socket, <c>cap_add</c>, <c>devices</c>), <c>params.path</c> is the use.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppElevatedUnsupported = "app.elevated.unsupported";

    /// <summary>
    /// The manifest runs its backend as root (<c>backend.root</c>) and asks for <c>params.right</c>, which runs a service
    /// in the host's user namespace (the host network, the host processes or a device other than <c>/dev/net/tun</c>):
    /// root there would be root on the box (D311).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppElevatedRootConflict = "app.elevated.root_conflict";

    /// <summary>The manifest asks for the capability <c>params.right</c> without <c>backend.root</c>; only root can use a capability (D311).</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppElevatedRootRequired = "app.elevated.root_required";

    /// <summary>
    /// The device node <c>params.path</c> the app holds the right for is missing, is no character device, or is a link to
    /// a node no app gets (D311), so its backend does not start.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AppDeviceUnavailable = "app.device.unavailable";

    /// <summary>
    /// The app needs the device <c>params.path</c> (a node or a device class, D387), and no such device is plugged in, so it
    /// cannot be installed now; plugging it in and trying again helps.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AppDeviceMissing = "app.device.missing";

    /// <summary>
    /// The manifest asks for the elevated right <c>params.right</c>, which only a backend can use, and the app has no
    /// <c>backend</c> (D388).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppElevatedBackendMissing = "app.elevated.backend_missing";

    /// <summary>
    /// Granting the critical right <c>params.right</c> (root on the box) needs the administrator to type the app's name in
    /// the critical step; the request carries <c>confirmCritical</c> with the app's id once that is done (D388).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppElevatedConfirmationRequired = "app.elevated.confirmation_required";

    /// <summary>
    /// The app runs only on the architectures in <c>params.supported</c> (its manifest's <c>arch</c>), not on this box's
    /// <c>params.arch</c>, so it cannot be installed here (D388).
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AppArchUnsupported = "app.arch.unsupported";

    /// <summary>Docker did not start or does not answer, so no app backend can run now.</summary>
    [ErrorStatus(HttpStatusCode.ServiceUnavailable)]
    public const string AppDockerUnavailable = "app.docker.unavailable";

    /// <summary>
    /// The app's <c>icon.svg</c> is refused; <c>params.reason</c> says why: <c>too_large</c> (over 64 KB), <c>malformed</c>
    /// (not UTF-8 or not well-formed XML), <c>not_svg</c>, <c>viewbox</c> (missing or not square), <c>doctype</c>,
    /// <c>processing_instruction</c>, <c>element_forbidden</c> (with <c>params.element</c>), <c>event_attribute</c> (with
    /// <c>params.attribute</c>), <c>external_href</c>, <c>style_import</c>, <c>style_url</c> or <c>style_escape</c>.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppIconInvalid = "app.icon.invalid";

    /// <summary>
    /// An image of the backend could not be loaded from the package or pulled by its digest; <c>params.image</c> is the
    /// reference of the Compose file.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string AppImageUnavailable = "app.image.unavailable";

    /// <summary>
    /// An image the box loaded or pulled has another id than <c>backend/images.lock.json</c> names; <c>params.image</c> is
    /// the reference. The box refuses to run it.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppImageMismatch = "app.image.mismatch";

    /// <summary>A schedule's <c>cron</c> is not five valid fields; <c>params.path</c> and <c>params.cron</c> name it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppManifestCronInvalid = "app.manifest.cron_invalid";

    /// <summary>
    /// A value that must be unique in the manifest appears twice (storage ids, schedule ids, file extensions, file action ids);
    /// <c>params.path</c> is the second one, <c>params.value</c> the value.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppManifestDuplicate = "app.manifest.duplicate";

    /// <summary>A part of the manifest needs a permission the manifest does not request; <c>params.path</c> names the part, <c>params.permission</c> the permission.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppManifestPermissionMissing = "app.manifest.permission_missing";

    /// <summary>The manifest's <c>id</c> is not an app id of D302; <c>params.id</c> is the value.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppManifestIdInvalid = "app.manifest.id_invalid";

    /// <summary>The id lies in <c>org.pithyx.*</c>, which only system apps and the official catalog may use; <c>params.id</c> is the value.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppManifestIdReserved = "app.manifest.id_reserved";

    /// <summary><c>pithyx.json</c> is not a JSON document in UTF-8, or an object in it has a key twice.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppManifestInvalidJson = "app.manifest.invalid_json";

    /// <summary>
    /// A name in the manifest refers to something it does not declare: an endpoint that is not in
    /// <c>backend.endpoints</c>, or a backend service of a storage request without a <c>backend</c>; <c>params.path</c> is
    /// the reference, <c>params.name</c> the name.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppManifestReferenceUnknown = "app.manifest.reference_unknown";

    /// <summary>
    /// The manifest breaks its JSON Schema (<c>sdk/schema/manifest.v2.schema.json</c>); <c>params.path</c> is the JSON
    /// Pointer of the value (of the missing or unknown field for <c>required</c> and <c>additionalProperties</c>),
    /// <c>params.keyword</c> the schema keyword it fails.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppManifestSchemaViolation = "app.manifest.schema_violation";

    /// <summary>The manifest's <c>pithyx</c> is not a SemVer range; <c>params.pithyx</c> is the value.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppManifestPithyxInvalid = "app.manifest.pithyx_invalid";

    /// <summary>The manifest's <c>sdk</c> is not a SemVer range; <c>params.sdk</c> is the value.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppManifestSdkInvalid = "app.manifest.sdk_invalid";

    /// <summary>The manifest's <c>manifestVersion</c> is one this version of Pithyx does not know; <c>params.version</c> and <c>params.supported</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppManifestVersionUnsupported = "app.manifest.version_unsupported";

    /// <summary>The window's <c>minSize</c> is larger than its <c>defaultSize</c> in width or height.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppManifestWindowSizeInvalid = "app.manifest.window_size_invalid";

    /// <summary>
    /// A folder cannot be mapped to a storage request of the app; <c>params.storage</c> names the request and
    /// <c>params.reason</c> says why: <c>unknown</c> (the app's manifest has no such request) or <c>access</c> (read and
    /// write for a request that asks for reading only).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppMappingInvalid = "app.mapping.invalid";

    /// <summary>
    /// The uploaded file is not a readable app package (a gzip-compressed tar archive); nothing of it was kept.
    /// <c>params.reason</c> says why: <c>gzip</c> (not gzip or damaged), <c>format</c> (not a ustar or pax archive, or a
    /// malformed header field), <c>checksum</c> (a header's checksum is wrong), <c>truncated</c> (the archive ends inside an
    /// entry or without its end marker), <c>trailing_data</c> (data after the end marker), <c>entry_type</c> (a link, device,
    /// FIFO or other entry that is not a regular file or folder; <c>params.path</c> names it), <c>extended_header</c> (a pax
    /// or GNU header that is malformed, global, or sets something other than the name and size) or <c>name_mismatch</c>
    /// (a long name that does not continue the entry's own name; <c>params.path</c>).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppPackageInvalid = "app.package.invalid";

    /// <summary>
    /// The files of an app package are not laid out as required; <c>params.path</c> names the file and
    /// <c>params.reason</c> says why: <c>missing</c> (<c>pithyx.json</c>, <c>icon.svg</c>, the entry or the Compose file),
    /// <c>unsafe</c> (an absolute path, empty segments, a segment starting with a dot, a character other than ASCII
    /// letters, digits and <c>._~@+-</c>, a segment over 255 or a path over 512 bytes, or more than 32 levels),
    /// <c>duplicate</c> (also when two paths differ only in case, or a file is in the way of a folder), <c>unexpected</c>
    /// (a folder other than <c>frontend/</c> and <c>backend/</c>, or files under <c>backend/</c> without a backend) or
    /// <c>reserved</c> (<c>frontend/api</c> and <c>frontend/api-*</c>, whose URLs belong to the backend).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppPackageLayoutInvalid = "app.package.layout_invalid";

    /// <summary>
    /// <c>backend/images.lock.json</c> does not fit: <c>params.reason</c> is <c>missing</c> (no lock), <c>invalid</c> (not a
    /// lock of version 1), <c>stale</c> (it does not list exactly the Compose file's images) or <c>platform</c> (an image
    /// has nothing for this box's architecture, <c>params.architecture</c>).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppPackageLockInvalid = "app.package.lock_invalid";

    /// <summary>
    /// The checked package is gone: it expired 15 minutes after the upload, it was installed or discarded, another
    /// administrator uploaded it, or the daemon restarted. Upload the file again.
    /// </summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string AppPackageNotFound = "app.package.not_found";

    /// <summary>
    /// The version needs a newer Pithyx: <c>params.range</c> is the manifest's <c>pithyx</c>, <c>params.version</c> the
    /// box's version.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AppPackageBoxTooOld = "app.package.box_too_old";

    /// <summary>
    /// A catalog cannot install an older version over a newer one whose stored data differs (<c>params.installed</c> and
    /// <c>params.target</c> are the <c>dataVersion</c>s, 0 for none); the rollback after an update can.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AppPackageDowngradeUnsupported = "app.package.downgrade_unsupported";

    /// <summary>
    /// The package is larger than an app package may be; <c>params.reason</c> says which limit and <c>params.limit</c> what
    /// it is: <c>size</c> (the file, in MB), <c>unpacked</c> (all files together, in MB), <c>files</c> (the number of entries)
    /// or <c>manifest</c> (<c>pithyx.json</c>, in KB).
    /// </summary>
    [ErrorStatus(HttpStatusCode.RequestEntityTooLarge)]
    public const string AppPackageTooLarge = "app.package.too_large";

    /// <summary>The app lacks a permission the call needs, or an administrator revoked it; <c>params.permission</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string AppPermissionDenied = "app.permission.denied";

    /// <summary>The app's manifest does not ask for the permission an administrator tried to grant or revoke; <c>params.permission</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppPermissionNotRequested = "app.permission.not_requested";

    /// <summary>
    /// Apps live on one pool, chosen at the first install; while an app is installed it cannot move. <c>params.pool</c>
    /// is the app pool.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AppPoolFixed = "app.pool.fixed";

    /// <summary>The first app needs a pool for the app data; none was chosen.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppPoolRequired = "app.pool.required";

    /// <summary>
    /// The app pool cannot take apps now; <c>params.pool</c> names it and <c>params.reason</c> says why: <c>missing</c> (not
    /// imported), <c>offline</c> (not online), <c>read_only</c>, <c>locked</c> (encrypted and locked) or <c>not_prepared</c>
    /// (a pool without the Pithyx layout).
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AppPoolUnavailable = "app.pool.unavailable";

    /// <summary>A key of an app's stored values is empty or longer than <c>params.maxLength</c> characters.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AppStorageKeyInvalid = "app.storage.key_invalid";

    /// <summary>
    /// The app's manifest has no storage request of this id, or no administrator assigned a folder to it yet;
    /// <c>params.storage</c> is the id asked for.
    /// </summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string AppStorageNotFound = "app.storage.not_found";

    /// <summary>A value an app stores is larger than its limit; <c>params.maxKb</c> is the limit.</summary>
    [ErrorStatus(HttpStatusCode.RequestEntityTooLarge)]
    public const string AppStorageTooLarge = "app.storage.too_large";

    /// <summary>
    /// A call of the daemon's API for apps without a valid app token: none, an unknown or expired one, one for something
    /// else, or one whose session, user or app access ended. The desktop asks for a new token.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Unauthorized)]
    public const string AppTokenInvalid = "app.token.invalid";

    /// <summary>An administrator deactivated the account; the password was right.</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string AuthAccountDisabled = "auth.account.disabled";

    [ErrorStatus(HttpStatusCode.Unauthorized)]
    public const string AuthChallengeExpired = "auth.challenge.expired";

    [ErrorStatus(HttpStatusCode.Unauthorized)]
    public const string AuthCredentialsInvalid = "auth.credentials.invalid";

    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string AuthCsrfHeaderMissing = "auth.csrf.header_missing";

    /// <summary>The user may not sign in to the desktop: it lacks the desktop login right. Shown only after the right password.</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string AuthDesktopNotAllowed = "auth.desktop.not_allowed";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AuthDisplayNameInvalid = "auth.display_name.invalid";

    /// <summary>The passkey or the answer of the authenticator was not accepted (unknown, removed, or a failed check).</summary>
    [ErrorStatus(HttpStatusCode.Unauthorized)]
    public const string AuthPasskeyInvalid = "auth.passkey.invalid";

    /// <summary>A user has at most this many passkeys (<c>max</c>).</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AuthPasskeyLimit = "auth.passkey.limit";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AuthPasskeyNameInvalid = "auth.passkey.name_invalid";

    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string AuthPasskeyNotFound = "auth.passkey.not_found";

    /// <summary>Passkeys need the box opened by name over HTTPS, not by address (<c>host</c>).</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AuthPasskeyUnavailable = "auth.passkey.unavailable";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AuthPasswordTooCommon = "auth.password.too_common";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AuthPasswordTooLong = "auth.password.too_long";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AuthPasswordTooShort = "auth.password.too_short";

    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string AuthPermissionDenied = "auth.permission.denied";

    [ErrorStatus(HttpStatusCode.TooManyRequests)]
    public const string AuthRateLimited = "auth.rate.limited";

    [ErrorStatus(HttpStatusCode.Unauthorized)]
    public const string AuthRecoveryInvalid = "auth.recovery.invalid";

    [ErrorStatus(HttpStatusCode.Unauthorized)]
    public const string AuthSessionExpired = "auth.session.expired";

    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AuthSetupAlreadyDone = "auth.setup.already_done";

    /// <summary>
    /// The action needs a step-up first (D311): the password again and, with two-factor sign-in on, an authenticator
    /// code. A step-up holds for five minutes in the session that made it.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string AuthStepUpRequired = "auth.step_up.required";

    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AuthTotpAlreadyEnabled = "auth.totp.already_enabled";

    [ErrorStatus(HttpStatusCode.Unauthorized)]
    public const string AuthTotpInvalid = "auth.totp.invalid";

    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string AuthTotpNotEnrolled = "auth.totp.not_enrolled";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AuthUsernameInvalid = "auth.username.invalid";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string AuthUsernameReserved = "auth.username.reserved";

    /// <summary>
    /// The app <c>params.id</c> is not installed, or its pool is away, so its data cannot be put back. Install it from
    /// the Store first; its files can also be restored into a folder.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupAppNotInstalled = "backup.app.not_installed";

    /// <summary>
    /// Only the whole data of the app <c>params.id</c> goes back in place, since single files would not fit to the rest;
    /// they can be restored into a folder or downloaded.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupAppPartial = "backup.app.partial";

    /// <summary>
    /// The backup's browse session ended (after ten minutes without a request, or for a run, a check or a change of a
    /// version). Open it again with the browse request.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupBrowseClosed = "backup.browse.closed";

    /// <summary>The integrity check found damage in the repository; restic's output is in the Log Center.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupCheckFailed = "backup.check.failed";

    /// <summary>
    /// A mirror's check found <c>params.count</c> files on the target whose content differed from the originals although
    /// size and time were the same, and copied them again.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupMirrorRepaired = "backup.mirror.repaired";

    /// <summary>
    /// The repair healed what the originals on the box could heal. <c>params.count</c> files and folders whose content
    /// the box no longer has were taken out of older versions (<c>params.reason</c> <c>removed</c>), or as many places
    /// there are still damaged (<c>damaged</c>).
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupRepairIncomplete = "backup.repair.incomplete";

    /// <summary>The repository on the target is damaged: files of versions may not be restorable. Repair the backup.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupRepositoryDamaged = "backup.repository.damaged";

    /// <summary>
    /// The restore test could not bring back every file as it was: <c>params.count</c> files, the first in
    /// <c>params.files</c>; the run names the first 100 with the reason.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupTestFailed = "backup.test.failed";

    /// <summary>A backup job runs or checks already; <c>params.name</c>. One run per job at a time.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupJobBusy = "backup.job.busy";

    /// <summary>
    /// A setting of a backup job is not valid; <c>params.field</c> names it (name, sources, schedule, retention,
    /// excludes, checkSchedule, checkReadPercent, testSchedule, testLimitGib, uploadLimitKib, downloadLimitKib, overdueHours, repository, existingKey;
    /// for a server backup also paths, destination and folder).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string BackupJobInvalid = "backup.job.invalid";

    /// <summary>Another backup job has this name already; <c>params.name</c>.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupJobNameTaken = "backup.job.name_taken";

    /// <summary>
    /// The backup cannot do this: <c>params.action</c> is <c>check</c>, <c>browse</c>, <c>restore</c> or <c>key</c>,
    /// which only versioned backups have, <c>edit</c> for a change meant for the other kind, or <c>share</c> for a mirror to a target over SMB. The versions of a server
    /// backup are restored in Files.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupJobUnsupported = "backup.job.unsupported";

    /// <summary>No backup job with this id; <c>params.id</c>.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string BackupJobNotFound = "backup.job.not_found";

    /// <summary>
    /// The target's folder <c>params.path</c> holds a repository already. Connect to it with its key, or choose another
    /// folder.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupRepositoryExists = "backup.repository.exists";

    /// <summary>Another process holds the repository's lock, for example a run of another box; restic says so for a while after a crash too.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupRepositoryLocked = "backup.repository.locked";

    /// <summary>No repository in the target's folder <c>params.path</c>.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupRepositoryNotFound = "backup.repository.not_found";

    /// <summary>The key does not open the repository.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string BackupRepositoryWrongKey = "backup.repository.wrong_key";

    /// <summary>
    /// restic stopped with an error the box does not know, <c>params.exitCode</c>, or took too long
    /// (<c>params.reason</c> <c>timeout</c>). Its output is in the Log Center.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string BackupRunFailed = "backup.run.failed";

    /// <summary>
    /// A restore could not finish: <c>params.reason</c> is <c>place</c> (no shared folder or home holds the original
    /// place <c>params.path</c> now), <c>file_system</c> (<c>params.path</c> is on another file system than its shared
    /// folder), <c>damaged</c> (<c>params.count</c> files are damaged in the backup, the first in <c>params.files</c>; what
    /// could be read of them is next to the others with the word damaged in the name), <c>errors</c> (restic could not
    /// restore <c>params.count</c> entries; the rest is in place and the Log Center names them), or for the app
    /// <c>params.id</c>, which then keeps the data it had: <c>app_damaged</c> and <c>app_errors</c>
    /// (<c>params.count</c> of its files are damaged in the backup or could not be restored) or <c>app_start</c> (its
    /// backend did not start with the restored data).
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupRestoreFailed = "backup.restore.failed";

    /// <summary>
    /// A source cannot be backed up now: <c>params.reason</c> is <c>unavailable</c> (its pool is locked or missing),
    /// <c>missing</c> (the folder <c>params.path</c> is gone) or <c>snapshot</c> (its snapshot could not be taken or
    /// mounted); <c>params.share</c> names the shared folder or home.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupSourceUnavailable = "backup.source.unavailable";

    /// <summary>The shared folder <c>params.share</c> is not a dataset of a pool, so the box cannot take a snapshot to back it up from.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupSourceUnsupported = "backup.source.unsupported";

    /// <summary>
    /// A server backup's destination <c>params.path</c> in the shared folder <c>params.share</c> cannot be made:
    /// <c>params.reason</c> is <c>exists</c> (a file or folder has the name already), <c>unsupported</c> (the shared folder
    /// is not a dataset of a pool) or <c>failed</c> (the dataset could not be created).
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupDestinationInvalid = "backup.destination.invalid";

    /// <summary>
    /// A server backup's destination is not there now: <c>params.reason</c> is <c>share</c> (its shared folder is gone),
    /// <c>unavailable</c> (the pool is locked or missing), <c>dataset</c> (its dataset is gone or not mounted) or
    /// <c>snapshot</c> (the run's version could not be taken);
    /// <c>params.path</c> names it.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupDestinationUnavailable = "backup.destination.unavailable";

    /// <summary>The server has no rsync, or no rrsync for the line in its authorized_keys. Install the package rsync there.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string BackupServerRsyncMissing = "backup.server.rsync_missing";

    /// <summary>
    /// The box signed in, but the server did not hand out the folder <c>params.path</c>: it does not exist, lies outside
    /// the folder its key may read, or may not be read. The server's message is in the Log Center.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupServerRefused = "backup.server.refused";

    /// <summary>
    /// The server's host keys could not be read; <c>params.reason</c> is <c>dns</c> (the name is unknown) or <c>none</c>
    /// (nothing answered on the port, or it offered no key of a known type), <c>timeout</c> when it took too long.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string BackupHostKeyScanFailed = "backup.host_key.scan_failed";

    /// <summary>
    /// A mirror needs rsync over SSH on the target, but the target has no rsync or lets the box in for SFTP only (a
    /// second box needs a user with SSH login).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string BackupTargetRsyncMissing = "backup.target.rsync_missing";

    /// <summary>The box signed in, but the server refused its key: it is not in the user's authorized_keys, or the user is wrong.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string BackupTargetAuthFailed = "backup.target.auth_failed";

    /// <summary>
    /// A sign-in with a password failed; <c>params.reason</c> is <c>wrong</c> (the user or the password), <c>off</c> (the
    /// server takes no passwords, so the box's key has to be added there by hand) or, over SMB, <c>share</c> (the user,
    /// the password, or this user may not open the shared folder).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string BackupTargetPasswordRefused = "backup.target.password_refused";

    /// <summary>The server of a target over SMB has no shared folder with the target's name for it.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string BackupTargetShareNotFound = "backup.target.share_not_found";

    /// <summary>
    /// The server answered with another host key than the one confirmed for the target, so the box did not connect;
    /// <c>params.fingerprint</c> is the key it sent, when ssh named it.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupTargetHostKeyChanged = "backup.target.host_key_changed";

    /// <summary>Backup jobs use the target; <c>params.jobs</c> names them. Delete them first.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupTargetInUse = "backup.target.in_use";

    /// <summary>A setting of a backup target is not valid; <c>params.field</c> names it (name, kind, host, port, user, path, share, password, hostKey).</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string BackupTargetInvalid = "backup.target.invalid";

    /// <summary>Another backup target has this name already; <c>params.name</c>.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupTargetNameTaken = "backup.target.name_taken";

    /// <summary>No backup target with this id; <c>params.id</c>.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string BackupTargetNotFound = "backup.target.not_found";

    /// <summary>
    /// The box signed in, but cannot use the target's folder <c>params.path</c>: <c>params.reason</c> is <c>path</c> (it
    /// does not exist and could not be made, or may not be entered), <c>write</c> (no file can be written there) or
    /// <c>full</c> (the target has no space left).
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string BackupTargetNotWritable = "backup.target.not_writable";

    /// <summary>
    /// The box could not reach the target's server; <c>params.reason</c> is <c>dns</c>, <c>refused</c>, <c>timeout</c>,
    /// <c>network</c>, <c>lost</c>, <c>protocol</c> (the server does not speak SMB 2 or newer) or <c>failed</c>.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string BackupTargetUnreachable = "backup.target.unreachable";

    /// <summary>The backup has no version with this id; it was deleted by the retention since. <c>params.id</c>.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string BackupVersionNotFound = "backup.version.not_found";

    /// <summary>The Compose file names the <c>env_file</c> <c>params.file</c>, which does not exist.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ContainersComposeEnvFileMissing = "containers.compose.env_file_missing";

    /// <summary>The Compose file cannot be used; <c>params.reason</c> is what Compose said about it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ContainersComposeInvalid = "containers.compose.invalid";

    /// <summary>Docker refused to start, stop or restart the container <c>params.name</c>; <c>params.reason</c> is its message.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string ContainersContainerCommandFailed = "containers.container.command_failed";

    /// <summary>No container with this id is on the box any more; <c>params.id</c>. A project that starts again may get new ones.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string ContainersContainerNotFound = "containers.container.not_found";

    /// <summary>The picture is none the box takes (PNG, JPEG, WebP, GIF, ICO or SVG) or larger than <c>params.maxKb</c> KB.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ContainersIconInvalid = "containers.icon.invalid";

    /// <summary>The project's web interface does not answer on a published port, or offers no icon.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string ContainersIconNotFound = "containers.icon.not_found";

    /// <summary>The image <c>params.image</c> could not be downloaded; <c>params.reason</c> is what Docker said.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string ContainersImagePullFailed = "containers.image.pull_failed";

    /// <summary>The container <c>params.name</c> does not run, so nothing can be opened in it.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ContainersContainerNotRunning = "containers.container.not_running";

    /// <summary>The amount of output to keep is not between <c>params.min</c> and <c>params.max</c> megabytes.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ContainersOutputSizeInvalid = "containers.output.size_invalid";

    /// <summary>Docker cannot give back the output of the container <c>params.name</c>, for example because its log driver sends it away; <c>params.reason</c> is its message.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string ContainersOutputUnreadable = "containers.output.unreadable";

    /// <summary>A container could not start because the port <c>params.port</c> of the box is taken.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ContainersPortTaken = "containers.port.taken";

    /// <summary>The user or the shell of a terminal is not written as Docker takes it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ContainersTerminalInvalid = "containers.terminal.invalid";

    /// <summary>As many terminals as the box allows (<c>params.max</c>) are open already.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ContainersTerminalTooMany = "containers.terminal.too_many";

    /// <summary>
    /// The service <c>params.service</c> builds its image itself (<c>build</c>), which the box does not do yet. Name a finished
    /// image.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ContainersProjectBuildUnsupported = "containers.project.build_unsupported";

    /// <summary>Something else starts, stops, changes or removes the project <c>params.name</c> right now.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ContainersProjectBusy = "containers.project.busy";

    /// <summary>
    /// Compose ended with <c>params.exitCode</c> when it started or stopped the project; <c>params.reason</c> has its last lines,
    /// for example that a port is in use.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string ContainersProjectCommandFailed = "containers.project.command_failed";

    /// <summary>
    /// Granting the critical right <c>params.right</c> (root on the box) needs the administrator to type the project's name; the
    /// request carries it in <c>confirmCritical</c> (D388, D447).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ContainersProjectConfirmationRequired = "containers.project.confirmation_required";

    /// <summary>The project's Compose file is not in its folder on the app pool any more.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ContainersProjectFilesMissing = "containers.project.files_missing";

    /// <summary>The folder <c>params.path</c> of a shared folder, which the project mounts, does not exist.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ContainersProjectFolderMissing = "containers.project.folder_missing";

    /// <summary>A link leads the mounted path <c>params.path</c> out of its shared folder or the project's folder.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ContainersProjectFolderOutside = "containers.project.folder_outside";

    /// <summary>
    /// A project's name has small letters, digits, <c>-</c> and <c>_</c>, starts with a letter or digit, is at most 50 characters
    /// long and does not start with <c>pithyx-</c>; <c>params.name</c>.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ContainersProjectNameInvalid = "containers.project.name_invalid";

    /// <summary>Another project has this name already; <c>params.name</c>.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ContainersProjectNameTaken = "containers.project.name_taken";

    /// <summary>No project with this id; <c>params.id</c>.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string ContainersProjectNotFound = "containers.project.not_found";

    /// <summary>
    /// The project's file asks for rights beyond the isolation that nobody granted yet: <c>params.rights</c>, separated by commas.
    /// Granting them is up to an administrator (D388).
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ContainersProjectRightsRequired = "containers.project.rights_required";

    /// <summary>
    /// The shared folder <c>params.share</c>, which the project mounts, cannot be reached; <c>params.reason</c> is
    /// <c>pool_missing</c>, <c>pool_unavailable</c>, <c>not_mounted</c> or <c>locked</c>.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ContainersProjectShareUnavailable = "containers.project.share_unavailable";

    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string DesktopDeviceNotFound = "desktop.device.not_found";

    /// <summary>A file default named an extension or a way to open files that is not valid.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string DesktopFileDefaultInvalid = "desktop.file_default.invalid";

    /// <summary>A user has <c>params.max</c> file defaults already.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string DesktopFileDefaultLimitReached = "desktop.file_default.limit_reached";

    /// <summary>The startup apps named an invalid app id, one twice, or more than <c>params.max</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string DesktopStartupAppsInvalid = "desktop.startup_apps.invalid";

    /// <summary>A change of a desktop item named an older version (If-Match); <c>params.version</c> is the current one.</summary>
    [ErrorStatus(HttpStatusCode.PreconditionFailed)]
    public const string DesktopItemConflict = "desktop.item.conflict";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string DesktopItemInvalid = "desktop.item.invalid";

    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string DesktopItemLimitReached = "desktop.item.limit_reached";

    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string DesktopItemNotFound = "desktop.item.not_found";

    /// <summary>A layout save named an older version (If-Match); <c>params.version</c> is the current one.</summary>
    [ErrorStatus(HttpStatusCode.PreconditionFailed)]
    public const string DesktopLayoutConflict = "desktop.layout.conflict";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string DesktopLayoutInvalid = "desktop.layout.invalid";

    [ErrorStatus(HttpStatusCode.RequestEntityTooLarge)]
    public const string DesktopLayoutTooLarge = "desktop.layout.too_large";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string DesktopNoteTooLong = "desktop.note.too_long";

    /// <summary>A file service cannot be switched on because its program is not installed; <c>params.service</c> is <c>smb</c> or <c>sftp</c>.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string FileServicesServiceUnavailable = "fileservices.service.unavailable";

    /// <summary>The SMB workgroup is empty, too long or has other characters than letters, digits, dots, dashes and underscores; <c>params.max</c> is the longest allowed.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FileServicesWorkgroupInvalid = "fileservices.workgroup.invalid";

    /// <summary>
    /// Giving users or groups who are not administrators access to the special folder Apps (D409) needs the
    /// confirmation that they can read every app's data, which may hold sensitive data of every user.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string FsAppsConfirmationRequired = "fs.apps.confirmation_required";

    /// <summary>The top level of Apps holds only the folders of the apps, which the box makes; nothing is created, renamed, moved or deleted there.</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string FsAppsRootFixed = "fs.apps.root_fixed";

    /// <summary>Apps has no recycle bin: what is deleted there is gone, so a delete must ask for it (<c>permanent</c>).</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsAppsTrashUnsupported = "fs.apps.trash_unsupported";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsCursorInvalid = "fs.cursor.invalid";

    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string FsEntryAccessDenied = "fs.entry.access_denied";

    /// <summary><c>params.name</c> is the name that is taken.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string FsEntryExists = "fs.entry.exists";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsEntryIsFolder = "fs.entry.is_folder";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsEntryNotFolder = "fs.entry.not_folder";

    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string FsEntryNotFound = "fs.entry.not_found";

    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string FsFolderNotEmpty = "fs.folder.not_empty";

    /// <summary><c>params.errno</c> is the Linux error number.</summary>
    [ErrorStatus(HttpStatusCode.InternalServerError)]
    public const string FsIoFailed = "fs.io.failed";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsNameInvalid = "fs.name.invalid";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsOperationIntoItself = "fs.operation.into_itself";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsOperationInvalid = "fs.operation.invalid";

    /// <summary><c>params.maxBytes</c> is the longest allowed path.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsPathInvalid = "fs.path.invalid";

    /// <summary>The user's quota on this shared folder is used up (D411); it counts every file the user owns there.</summary>
    [ErrorStatus(HttpStatusCode.InsufficientStorage)]
    public const string FsQuotaExceeded = "fs.quota.exceeded";

    /// <summary>A user's quota on a shared folder is below the smallest one; <c>params.minBytes</c> is that size.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsQuotaInvalid = "fs.quota.invalid";

    [ErrorStatus(HttpStatusCode.RequestedRangeNotSatisfiable)]
    public const string FsRangeNotSatisfiable = "fs.range.not_satisfiable";

    /// <summary>Deleting a shared folder needs an explicit choice of what happens with its data: <c>keep</c> or <c>destroy</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsShareDataChoiceRequired = "fs.share.data_choice_required";

    /// <summary>No dataset name can be made from the shared folder's name (it has no letter or digit from a to z or 0 to 9); <c>params.name</c> is the name.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsShareDatasetNameInvalid = "fs.share.dataset_name_invalid";

    /// <summary>A description is longer than <c>params.max</c> characters or holds control characters.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsShareDescriptionInvalid = "fs.share.description_invalid";

    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string FsShareExists = "fs.share.exists";

    /// <summary>Registering an existing folder as a share works only on a development machine; elsewhere shared folders are datasets.</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string FsShareFolderDevOnly = "fs.share.folder_dev_only";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsShareInvalid = "fs.share.invalid";

    /// <summary>The typed name does not match the shared folder's name; <c>params.name</c> is its name.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsShareNameMismatch = "fs.share.name_mismatch";

    /// <summary>The name would take a place Pithyx uses itself (the dataset <c>homes</c>, or a section name of Samba such as <c>global</c> or <c>printers</c>); <c>params.name</c> is the dataset name.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsShareNameReserved = "fs.share.name_reserved";

    /// <summary>The shared folder is a plain folder, not a dataset, so its files can only be kept.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string FsShareNoDataset = "fs.share.no_dataset";

    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string FsShareNotFound = "fs.share.not_found";

    /// <summary>
    /// A user reads or writes a file of the shared folder <c>params.name</c> over SFTP right now, so its dataset cannot
    /// be destroyed, renamed or exported; <c>params.user</c> is that user. Nothing was changed.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string FsShareInUse = "fs.share.in_use";

    /// <summary>
    /// The share exists and the user may use it, but its dataset cannot be reached now; <c>params.name</c> is the share
    /// and <c>params.reason</c> one of <c>pool_missing</c>, <c>pool_unavailable</c> or <c>not_mounted</c>
    /// (<see cref="Shares.ShareAvailability"/>). It comes back once its pool does.
    /// </summary>
    [ErrorStatus(HttpStatusCode.ServiceUnavailable)]
    public const string FsShareUnavailable = "fs.share.unavailable";

    /// <summary>Another dataset already mounts where the new shared folder would; <c>params.path</c> is the place.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string FsSharePathTaken = "fs.share.path_taken";

    /// <summary>The pool has no <c>&lt;pool&gt;/pithyx/shares</c> dataset, so no shared folder is created on it; <c>params.pool</c> is its name.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string FsSharePoolNotPrepared = "fs.share.pool_not_prepared";

    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string FsShareReadOnly = "fs.share.read_only";

    /// <summary>The special folder Apps is part of the box: its name and description stay, it is offered over SMB only, and it is never deleted.</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string FsShareSystem = "fs.share.system";

    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string FsThumbnailNotFound = "fs.thumbnail.not_found";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsThumbnailTooMany = "fs.thumbnail.too_many";

    /// <summary><c>params.max</c> is the longest allowed retention in days.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsTrashRetentionInvalid = "fs.trash.retention_invalid";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string FsUploadIncomplete = "fs.upload.incomplete";

    /// <summary>The shared folder does not show previous versions (D411); its restore points are still in Storage.</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string FsVersionDisabled = "fs.version.disabled";

    /// <summary>The share's dataset has no snapshot of this name, or the path is not in it.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string FsVersionNotFound = "fs.version.not_found";

    [ErrorStatus(HttpStatusCode.InsufficientStorage)]
    public const string FsVolumeFull = "fs.volume.full";

    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string FsVolumeReadOnly = "fs.volume.read_only";

    /// <summary>
    /// The choice for a deleted user's home is incomplete: <c>move</c> needs a shared folder (<c>shareId</c>),
    /// <c>delete</c> the user name typed (<c>confirm</c>).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string HomesChoiceInvalid = "homes.choice.invalid";

    /// <summary>
    /// The home still has its user; only the home of a deleted user is deleted or moved on its own, and a user's home
    /// only while its pool is gone.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string HomesHomeInUse = "homes.home.in_use";

    /// <summary>The typed name is not the home's folder or the user's name; <c>params.name</c> is the expected one.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string HomesHomeNameMismatch = "homes.home.name_mismatch";

    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string HomesHomeNotFound = "homes.home.not_found";

    /// <summary>The homes are moving to another pool already; the next change waits until the move ended.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string HomesMoveRunning = "homes.move.running";

    /// <summary>
    /// The pool has too little free space for the homes: <c>params.neededBytes</c> and <c>params.availableBytes</c>
    /// say how much.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string HomesPoolNoSpace = "homes.pool.no_space";

    /// <summary>The target pool has a home of this name already; <c>params.folder</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string HomesPoolTaken = "homes.pool.taken";

    /// <summary>
    /// The pool cannot take the homes: <c>params.pool</c> names it, <c>params.reason</c> is <c>missing</c>,
    /// <c>offline</c>, <c>read_only</c>, <c>not_prepared</c> (no Pithyx layout), <c>locked</c> or <c>not_mounted</c>.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string HomesPoolUnavailable = "homes.pool.unavailable";

    /// <summary>The homes are on this pool already.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string HomesPoolUnchanged = "homes.pool.unchanged";

    /// <summary>A quota is 0 or at least 1 MiB (<c>params.minBytes</c>); a negative one is refused.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string HomesQuotaInvalid = "homes.quota.invalid";

    /// <summary>The box misses a requirement of the installer; <c>params.check</c> names it (see <c>InstallerCheck</c>).</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string InstallerCheckFailed = "installer.check.failed";

    /// <summary>The call needs the browser that owns the installation.</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string InstallerClaimRequired = "installer.claim.required";

    /// <summary>Another browser owns the installation.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string InstallerClaimTaken = "installer.claim.taken";

    /// <summary>The system goes onto one disk or a mirror of two different disks.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string InstallerDiskCount = "installer.disk.count";

    /// <summary>A chosen disk cannot hold the system; <c>params.diskId</c> and <c>params.reason</c> say which and why.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string InstallerDiskUnsuitable = "installer.disk.unsuitable";

    /// <summary>The user did not confirm that the chosen disks are erased.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string InstallerEraseNotConfirmed = "installer.erase.not_confirmed";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string InstallerHostnameInvalid = "installer.hostname.invalid";

    /// <summary>A step of the installation failed; <c>params.step</c> names it. The log of the live system has the command.</summary>
    [ErrorStatus(HttpStatusCode.InternalServerError)]
    public const string InstallerInstallFailed = "installer.install.failed";

    /// <summary>The installation runs already or is done.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string InstallerInstallRunning = "installer.install.running";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string InstallerKeyboardInvalid = "installer.keyboard.invalid";

    /// <summary>The box restarts only once the installation is done.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string InstallerRebootNotReady = "installer.reboot.not_ready";

    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string JobsJobNotFound = "jobs.job.not_found";

    /// <summary>The app id of a log request is not a valid app id.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string LogsAppInvalid = "logs.app.invalid";

    /// <summary>The archive's pool cannot hold it (missing, locked, read-only or without the Pithyx layout); <c>params.pool</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string LogsArchivePoolUnavailable = "logs.archive.pool_unavailable";

    /// <summary>An app sent more log entries in one request than allowed; <c>params.max</c> is the limit.</summary>
    [ErrorStatus(HttpStatusCode.RequestEntityTooLarge)]
    public const string LogsBatchTooLarge = "logs.batch.too_large";

    /// <summary>A log query has an invalid cursor, time range or limit.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string LogsQueryInvalid = "logs.query.invalid";

    /// <summary>A retention setting is out of range; <c>params.field</c>, <c>params.min</c> and <c>params.max</c> say which and what is allowed.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string LogsSettingsInvalid = "logs.settings.invalid";

    /// <summary>A static address is not valid: it needs a prefix length and must be a usable address of its family; <c>params.name</c> is the interface, <c>params.field</c> <c>ipv4Address</c> or <c>ipv6Address</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkAddressInvalid = "network.address.invalid";

    /// <summary>Applying the network change failed and it was rolled back; <c>params.command</c> names what failed.</summary>
    [ErrorStatus(HttpStatusCode.InternalServerError)]
    public const string NetworkApplyFailed = "network.apply.failed";

    /// <summary>A card cannot join the bond; <c>params.name</c> is the bond, <c>params.member</c> the card, <c>params.reason</c> <c>not_card</c>, <c>configured</c> (it has settings of its own), <c>other_bond</c> or <c>vlan_parent</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkBondMemberInvalid = "network.bond.member_invalid";

    /// <summary>A bond needs at least one card; <c>params.name</c> is the bond.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkBondMembersMissing = "network.bond.members_missing";

    /// <summary>The primary card of an active-backup bond must be one of its cards; <c>params.name</c> is the bond.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkBondPrimaryInvalid = "network.bond.primary_invalid";

    /// <summary>The settings are the ones the box has already; nothing to change.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkChangeEmpty = "network.change.empty";

    /// <summary>No change with this id waits for its confirmation; it was confirmed, reverted or rolled back.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string NetworkChangeNotFound = "network.change.not_found";

    /// <summary>Another change of the network waits for its confirmation; keep or undo it first.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string NetworkChangePending = "network.change.pending";

    /// <summary>After the change no interface would have an address, so nobody could reach the box.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkConfigUnreachable = "network.config.unreachable";

    /// <summary>The interface chosen for the default route has no settings, is off or gets no gateway; <c>params.name</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkDefaultInterfaceInvalid = "network.default_interface.invalid";

    /// <summary>A name server is not an IPv4 or IPv6 address; <c>params.server</c> is what was entered.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkDnsInvalid = "network.dns.invalid";

    /// <summary>At most <c>params.max</c> name servers.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkDnsTooMany = "network.dns.too_many";

    /// <summary>nft refused the firewall rules for the file services; the setting is saved and the Log Center has the details.</summary>
    [ErrorStatus(HttpStatusCode.InternalServerError)]
    public const string NetworkFirewallFailed = "network.firewall.failed";

    /// <summary>A gateway is not an address inside the interface's network (or, for IPv6, link-local); <c>params.name</c> is the interface, <c>params.field</c> <c>ipv4Gateway</c> or <c>ipv6Gateway</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkGatewayInvalid = "network.gateway.invalid";

    /// <summary>Pithyx may not change the host name, name servers, search domains or default route here: on a development machine it never does.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string NetworkGlobalNotChangeable = "network.global.not_changeable";

    /// <summary>A host name is one label of letters, digits and hyphens, 1 to 63 characters, not starting or ending with a hyphen.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkHostNameInvalid = "network.host_name.invalid";

    /// <summary>Two interfaces have the same name, or a bond or VLAN takes the name of another interface; <c>params.name</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkInterfaceDuplicate = "network.interface.duplicate";

    /// <summary>The settings do not fit the interface: card settings for a bond or VLAN, or a bond or VLAN without its part; <c>params.name</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkInterfaceKindInvalid = "network.interface.kind_invalid";

    /// <summary>A bond or VLAN name is 1 to 15 lower-case letters, digits, dots, hyphens or underscores, starts with a letter and does not start with a name Docker, the apps or systemd use; <c>params.name</c> is the name.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkInterfaceNameInvalid = "network.interface.name_invalid";

    /// <summary>Pithyx may not change this interface here; on a development machine only the cards in /etc/pithyx/test-nics change. <c>params.name</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string NetworkInterfaceNotChangeable = "network.interface.not_changeable";

    /// <summary>The system has no card with this name; <c>params.name</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkInterfaceUnknown = "network.interface.unknown";

    /// <summary>The MTU must be between <c>params.min</c> and <c>params.max</c> bytes (IPv6 needs 1280); <c>params.name</c> is the interface.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkMtuInvalid = "network.mtu.invalid";

    /// <summary>A search domain is not a valid domain name; <c>params.domain</c> is what was entered.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkSearchDomainInvalid = "network.search_domain.invalid";

    /// <summary>At most <c>params.max</c> search domains.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkSearchDomainTooMany = "network.search_domain.too_many";

    /// <summary>The parent has a VLAN with this id already; <c>params.parent</c> and <c>params.id</c> name it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkVlanDuplicate = "network.vlan.duplicate";

    /// <summary>A VLAN id is 1 to 4094; <c>params.name</c> is the VLAN.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkVlanIdInvalid = "network.vlan.id_invalid";

    /// <summary>A VLAN needs a card or a bond as its parent, not a card in a bond; <c>params.name</c> is the VLAN, <c>params.parent</c> the parent.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NetworkVlanParentInvalid = "network.vlan.parent_invalid";

    /// <summary>A notification channel is invalid; <c>params.field</c> names the field (name, kind, recipients, url, format, headers, categories).</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NotificationsChannelInvalid = "notifications.channel.invalid";

    /// <summary>A notification channel could not deliver; <c>params.detail</c> has the server's words or <c>timeout</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string NotificationsChannelFailed = "notifications.channel.failed";

    /// <summary>There are already <c>params.max</c> channels.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string NotificationsChannelLimitReached = "notifications.channel.limit_reached";

    /// <summary>No channel with this id belongs to the user (or to the box, for the system's channels).</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string NotificationsChannelNotFound = "notifications.channel.not_found";

    /// <summary>The box speaks no such language; <c>params.language</c> is the one asked for.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NotificationsLanguageUnsupported = "notifications.language.unsupported";

    /// <summary>The SMTP settings are invalid; <c>params.field</c> names the field (host, port, security, username, password, from).</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NotificationsSmtpInvalid = "notifications.smtp.invalid";

    /// <summary>An email channel needs the SMTP server an administrator sets up in Settings &gt; Notifications.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string NotificationsSmtpMissing = "notifications.smtp.missing";

    /// <summary>An app notification is invalid; <c>params.field</c> names the field (app, title, body, actions, data, tag, category), <c>params.maxLength</c> its limit.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NotificationsMessageInvalid = "notifications.message.invalid";

    /// <summary>No app the user may open has this notification category (D390); <c>params.app</c> and <c>params.category</c> name it.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string NotificationsCategoryNotFound = "notifications.category.not_found";

    /// <summary>A cell of the notification matrix names an event the box does not report (D407); <c>params.event</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string NotificationsEventUnknown = "notifications.event.unknown";

    /// <summary>The signed-in user has no notification with this id (it was deleted, or belongs to someone else).</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string NotificationsNotificationNotFound = "notifications.notification.not_found";

    /// <summary>A grant names an unknown resource, a level that does not fit it (<c>read</c> or <c>readWrite</c> for a shared folder, <c>allow</c> for the rest) or a resource twice; <c>params.resource</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string PermissionsGrantInvalid = "permissions.grant.invalid";

    /// <summary>The signed-in user may not use the proxy host <c>params.host</c>, which lets in only some users and groups.</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string ProxyAccessDenied = "proxy.access.denied";

    /// <summary>The domain's CAA records forbid the ACME authority; <c>params.name</c> is the domain, <c>params.detail</c> the authority's words.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string ProxyAcmeCaa = "proxy.acme.caa";

    /// <summary>The ACME authority could not reach the box on port 80 for a domain; <c>params.name</c>, <c>params.detail</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string ProxyAcmeConnection = "proxy.acme.connection";

    /// <summary>The ACME directory is not an <c>https</c> URL.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyAcmeDirectoryInvalid = "proxy.acme.directory_invalid";

    /// <summary>The ACME authority found no DNS record of a domain; <c>params.name</c>, <c>params.detail</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string ProxyAcmeDns = "proxy.acme.dns";

    /// <summary>The contact address for the ACME authority is not an email address.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyAcmeEmailInvalid = "proxy.acme.email_invalid";

    /// <summary>The ACME authority refused a certificate for another reason; <c>params.name</c>, <c>params.detail</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string ProxyAcmeFailed = "proxy.acme.failed";

    /// <summary>A public ACME authority never certifies the domain: an address, a single label or a local name; <c>params.name</c> is it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyAcmeNameNotPublic = "proxy.acme.name_not_public";

    /// <summary>The ACME authority does not certify the domain by its policy; <c>params.name</c>, <c>params.detail</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string ProxyAcmeNameRejected = "proxy.acme.name_rejected";

    /// <summary>The host does not use a certificate from the ACME authority.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ProxyAcmeNotAcme = "proxy.acme.not_acme";

    /// <summary>The box serves no plain HTTP port for proxy hosts, where the ACME authority checks a domain.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ProxyAcmePortUnavailable = "proxy.acme.port_unavailable";

    /// <summary>The certificate of the host is being requested from the ACME authority already.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ProxyAcmeRunning = "proxy.acme.running";

    /// <summary>The ACME authority's rate limit was reached; <c>params.name</c>, <c>params.detail</c>. The box tries again later.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string ProxyAcmeRateLimited = "proxy.acme.rate_limited";

    /// <summary>Hosts use the ACME authority only after an administrator agreed to its terms of service.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ProxyAcmeTermsRequired = "proxy.acme.terms_required";

    /// <summary>Another server than the box answered the ACME authority's check of a domain; <c>params.name</c>, <c>params.detail</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string ProxyAcmeUnauthorized = "proxy.acme.unauthorized";

    /// <summary>The ACME authority's directory could not be read; <c>params.detail</c> is the address or the reason.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string ProxyAcmeUnreachable = "proxy.acme.unreachable";

    /// <summary>A wildcard domain needs a DNS-01 check, which the box does not do; <c>params.name</c> is it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyAcmeWildcard = "proxy.acme.wildcard";

    /// <summary>The proxy host does not let the client's address in (its allowed or denied addresses).</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string ProxyAddressDenied = "proxy.address.denied";

    /// <summary><c>params.value</c> is no IP address and no CIDR range such as <c>192.168.1.0/24</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyAddressInvalid = "proxy.address.invalid";

    /// <summary>The proxy host needs its Basic Auth or the Pithyx sign-in first (a page gets a redirect to the sign-in instead).</summary>
    [ErrorStatus(HttpStatusCode.Unauthorized)]
    public const string ProxyAuthRequired = "proxy.auth.required";

    /// <summary>The Basic Auth user <c>params.username</c> is empty, longer than 64 characters, has a colon or appears twice, or its password is empty or longer than 1024 characters.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyBasicAuthInvalid = "proxy.basic_auth.invalid";

    /// <summary>The new Basic Auth user <c>params.username</c> needs a password.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyBasicAuthPasswordMissing = "proxy.basic_auth.password_missing";

    /// <summary>A host with its own certificate needs the certificate and its key in PEM.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyCertificateMissing = "proxy.certificate.missing";

    /// <summary>The uploaded certificate does not cover the host's domain <c>params.name</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyCertificateNameMismatch = "proxy.certificate.name_mismatch";

    /// <summary><c>params.name</c> is no DNS name (an IP address is none either); a leading <c>*.</c> needs two labels after it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyDomainInvalid = "proxy.domain.invalid";

    /// <summary>Another proxy or redirect host already answers <c>params.name</c>.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ProxyDomainTaken = "proxy.domain.taken";

    /// <summary>A host needs at least one domain.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyDomainsMissing = "proxy.domains.missing";

    /// <summary>More domains than allowed; <c>params.max</c> is the limit.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyDomainsTooMany = "proxy.domains.too_many";

    /// <summary>The header <c>params.name</c> has an invalid name, appears twice, is one the proxy sets itself or has a value with a line break or longer than 4096 characters.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyHeaderInvalid = "proxy.header.invalid";

    /// <summary>More headers than allowed; <c>params.max</c> is the limit.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyHeadersTooMany = "proxy.headers.too_many";

    /// <summary>No proxy host has the number <c>params.id</c>.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string ProxyHostNotFound = "proxy.host.not_found";

    /// <summary>No enabled proxy or redirect host answers this name, and the administrator chose 404 for unknown names.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string ProxyHostUnknown = "proxy.host.unknown";

    /// <summary>The value of <c>params.limit</c> lies outside <c>params.min</c> to <c>params.max</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyLimitOutOfRange = "proxy.limit.out_of_range";

    /// <summary>The proxy host's target is the proxy itself; the request would go round in circles.</summary>
    [ErrorStatus(HttpStatusCode.LoopDetected)]
    public const string ProxyLoopDetected = "proxy.loop.detected";

    /// <summary>No redirect host has the number <c>params.id</c>.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string ProxyRedirectNotFound = "proxy.redirect.not_found";

    /// <summary><c>params.status</c> is no redirect status; use 301, 302, 307 or 308.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyRedirectStatusInvalid = "proxy.redirect.status_invalid";

    /// <summary><c>params.target</c> is no absolute http or https address (without a user name).</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyRedirectTargetInvalid = "proxy.redirect.target_invalid";

    /// <summary><c>params.address</c> is no http or https address without a path, such as <c>https://nas.home.arpa:7484</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxySignInAddressInvalid = "proxy.sign_in.address_invalid";

    /// <summary>The sign-in of the host names the group <c>params.name</c>, which does not exist.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxySignInGroupNotFound = "proxy.sign_in.group_not_found";

    /// <summary>The sign-in of the host names the user <c>params.name</c>, who does not exist.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxySignInUserNotFound = "proxy.sign_in.user_not_found";

    /// <summary>A stream's name is longer than <c>params.max</c> characters or has control characters.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyStreamNameInvalid = "proxy.stream.name_invalid";

    /// <summary>No stream has the number <c>params.id</c>.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string ProxyStreamNotFound = "proxy.stream.not_found";

    /// <summary>Another program already listens on port <c>params.port</c>.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ProxyStreamPortInUse = "proxy.stream.port_in_use";

    /// <summary>Port <c>params.port</c> is below 1024; confirm it explicitly.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyStreamPortPrivileged = "proxy.stream.port_privileged";

    /// <summary>Port <c>params.port</c> belongs to a service of the box (FTP, SSH, the web ports, SMB, 7484 or FTP's passive ports).</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyStreamPortReserved = "proxy.stream.port_reserved";

    /// <summary>Another stream already uses port <c>params.port</c> with the same protocol.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string ProxyStreamPortTaken = "proxy.stream.port_taken";

    /// <summary>A stream needs TCP, UDP or both.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyStreamProtocolMissing = "proxy.stream.protocol_missing";

    /// <summary><c>params.host</c> is no DNS name or IP address, or the scheme is not http or https.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyTargetInvalid = "proxy.target.invalid";

    /// <summary>The target is this box on port <c>params.port</c>, where the proxy itself answers.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyTargetLoop = "proxy.target.loop";

    /// <summary>The target <c>params.host</c>:<c>params.port</c> is this box; confirm that the host should lead to one of its own services.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyTargetOnBox = "proxy.target.on_box";

    /// <summary>The proxy host's target did not answer in time.</summary>
    [ErrorStatus(HttpStatusCode.GatewayTimeout)]
    public const string ProxyTargetTimeout = "proxy.target.timeout";

    /// <summary>The proxy host's target cannot be reached or broke off its answer.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string ProxyTargetUnavailable = "proxy.target.unavailable";

    /// <summary>The address belongs to no enabled proxy host with the Pithyx sign-in.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string ProxyTicketTargetInvalid = "proxy.ticket.target_invalid";

    /// <summary>The proxy host does not pass WebSockets on.</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string ProxyWebSocketsDisabled = "proxy.websockets.disabled";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string RealtimeMessageInvalid = "realtime.message.invalid";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string RealtimeTopicInvalid = "realtime.topic.invalid";

    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string RealtimeTopicUnknown = "realtime.topic.unknown";

    [ErrorStatus(HttpStatusCode.UpgradeRequired)]
    public const string RealtimeUpgradeRequired = "realtime.upgrade.required";

    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string RequestBodyInvalid = "request.body.invalid";

    [ErrorStatus(HttpStatusCode.UnsupportedMediaType)]
    public const string RequestMediaTypeUnsupported = "request.media_type.unsupported";

    [ErrorStatus(HttpStatusCode.MethodNotAllowed)]
    public const string RequestMethodNotAllowed = "request.method.not_allowed";

    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string RequestRouteNotFound = "request.route.not_found";

    /// <summary>No current storage alert has this key (it went away); <c>params.key</c> is the key sent.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string StorageAlertNotFound = "storage.alert.not_found";

    /// <summary>A storage command of a plan failed; <c>params.command</c> is the program, <c>params.exitCode</c> its exit code, <c>params.stderr</c> the first 500 characters of what it said.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string StorageCommandFailed = "storage.command.failed";

    /// <summary>
    /// A storage command of a plan did not finish in time, usually because a disk stopped answering and ZFS waits for it in
    /// the kernel. The command may still finish later or wait until a restart. <c>params.command</c> is the program and its
    /// subcommand (<c>zpool destroy</c>), <c>params.minutes</c> how long the plan waited.
    /// </summary>
    [ErrorStatus(HttpStatusCode.GatewayTimeout)]
    public const string StorageCommandTimedOut = "storage.command.timed_out";

    /// <summary>Compression Pithyx does not set; <c>params.compression</c> is the value sent. Allowed: <c>off</c>, <c>lz4</c>, <c>zle</c>, <c>zstd</c>, <c>zstd-1</c> to <c>zstd-19</c>, <c>gzip</c>, <c>gzip-1</c> to <c>gzip-9</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageDatasetCompressionInvalid = "storage.dataset.compression_invalid";

    /// <summary>A dataset with this name exists already; <c>params.name</c> is the name.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageDatasetExists = "storage.dataset.exists";

    /// <summary>A share has its folder in the dataset or one of its children, so it is not destroyed; <c>params.dataset</c> is the dataset, <c>params.share</c> the share's name.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageDatasetInUseByShare = "storage.dataset.in_use_by_share";

    /// <summary>A quota or reservation below zero; <c>params.property</c> is <c>quota</c> or <c>reservation</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageDatasetLimitInvalid = "storage.dataset.limit_invalid";

    /// <summary>Pithyx finds this dataset by its name (a home, an app or system data), so it is not renamed or destroyed here; <c>params.dataset</c> is its name.</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string StorageDatasetManaged = "storage.dataset.managed";

    /// <summary>Dataset names use letters, digits, <c>.</c>, <c>-</c> and <c>_</c> and start with a letter or digit, up to 64 characters.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageDatasetNameInvalid = "storage.dataset.name_invalid";

    /// <summary>The typed name does not match the dataset's full name; <c>params.name</c> is the dataset's name.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageDatasetNameMismatch = "storage.dataset.name_mismatch";

    /// <summary>No dataset of this name on the pool (any more); <c>params.dataset</c> is the name sent.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string StorageDatasetNotFound = "storage.dataset.not_found";

    /// <summary>The dataset does not take this setting: volumes, the pool root and the Pithyx layout datasets take only compression, and record size is for file systems; <c>params.dataset</c> and <c>params.property</c> say which.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageDatasetPropertyUnsupported = "storage.dataset.property_unsupported";

    /// <summary>The pool root or a dataset of the Pithyx layout (<c>pithyx</c>, <c>shares</c>, <c>homes</c>, <c>apps</c>, <c>system</c>, <c>volumes</c>) is never renamed or destroyed; <c>params.dataset</c> is its name.</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string StorageDatasetProtected = "storage.dataset.protected";

    /// <summary>A quota below the space the dataset uses now; <c>params.usedBytes</c> is that space.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageDatasetQuotaBelowUsed = "storage.dataset.quota_below_used";

    /// <summary>Record sizes are powers of two from <c>params.minBytes</c> to <c>params.maxBytes</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageDatasetRecordSizeInvalid = "storage.dataset.record_size_invalid";

    /// <summary>A reservation above what the pool can give the dataset now; <c>params.maxBytes</c> is the most it can get.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageDatasetReservationTooLarge = "storage.dataset.reservation_too_large";

    /// <summary>The request changes nothing: every setting sent has its current value already; <c>params.dataset</c> is the dataset.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageDatasetUnchanged = "storage.dataset.unchanged";

    /// <summary>A disk named in the request does not exist (any more); <c>params.disk</c> is its id.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string StorageDiskNotFound = "storage.disk.not_found";

    /// <summary>A mirror disk is smaller than the group it would join; <c>params.disk</c> is its device name.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageDiskTooSmall = "storage.disk.too_small";

    /// <summary>The disk guard refused a disk; <c>params.disk</c> is its id and <c>params.reason</c> the guard's reason.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageDiskRefused = "storage.disk.refused";

    /// <summary>
    /// Encryption is chosen when a pool is created, and becomes available with the key vault. Pithyx 1.2 encrypts pools
    /// (D384) and no longer answers with it; the code stays, as every published code does.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageEncryptionUnavailable = "storage.encryption.unavailable";

    /// <summary>The text is not a pool key: a key has 56 characters after <c>PXPK</c>, and its last characters check the others, so a typo shows here.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageEncryptionKeyInvalid = "storage.encryption.key_invalid";

    /// <summary>The key is a pool key, but not the one of this pool; <c>params.name</c> is the pool.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageEncryptionKeyWrong = "storage.encryption.key_wrong";

    /// <summary>The action needs the pool's key: an encrypted new pool, or a pool to unlock whose key is not in the key vault. <c>params.name</c> is the pool.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageEncryptionKeyRequired = "storage.encryption.key_required";

    /// <summary>
    /// The pool's key could not be written to the key vault on the system disk (full, read-only or broken). The pool is
    /// unlocked; at the next start it waits for its key to be typed. <c>params.name</c> is the pool.
    /// </summary>
    [ErrorStatus(HttpStatusCode.InternalServerError)]
    public const string StorageEncryptionVaultFailed = "storage.encryption.vault_failed";

    /// <summary>The key vault holds no key of this pool, so there is nothing to show; <c>params.name</c> is the pool.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string StorageEncryptionNotInVault = "storage.encryption.not_in_vault";

    /// <summary>
    /// The USB stick is gone, or it is not one a pool key can be written to: a stick or other removable disk with a FAT,
    /// exFAT or ext file system that nothing has mounted. <c>params.device</c> names it.
    /// </summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string StorageUsbNotFound = "storage.usb.not_found";

    /// <summary>The USB stick is write-protected, so the key cannot be written to it; <c>params.stick</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageUsbReadOnly = "storage.usb.read_only";

    /// <summary>
    /// The USB stick could not be mounted (a damaged file system, or the stick was pulled); <c>params.stick</c> names it and
    /// <c>params.reason</c> is what <c>mount</c> said. Nothing on the stick was changed.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageUsbUnreadable = "storage.usb.unreadable";

    /// <summary>
    /// The key could not be written to the USB stick, or not read back the same (the stick is full, write-protected by its
    /// file system, broken or was pulled). Do not rely on this stick; <c>params.stick</c> names it and
    /// <c>params.reason</c> says what failed.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageUsbWriteFailed = "storage.usb.write_failed";

    /// <summary>The pool is not encrypted by Pithyx (its <c>&lt;pool&gt;/pithyx</c> has no key of its own); <c>params.name</c> is the pool.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoragePoolNotEncrypted = "storage.pool.not_encrypted";

    /// <summary>The pool is locked: unlock it with its key first. <c>params.name</c> is the pool.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoragePoolLocked = "storage.pool.locked";

    /// <summary>
    /// The pool is unlocked already and no key was given to keep in the key vault: type the key to keep it there (it is
    /// checked first), or change the key, which stores the new one. <c>params.name</c> is the pool.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoragePoolNotLocked = "storage.pool.not_locked";

    /// <summary>A device of the pool is on no disk the daemon knows, so the disk guard cannot check it; <c>params.device</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageImportDeviceUnknown = "storage.import.device_unknown";

    /// <summary>The pool was last used by another system: importing it needs <c>force</c> and its name typed; <c>params.name</c> is the name.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageImportForceRequired = "storage.import.force_required";

    /// <summary>A new scan does not find the pool (any more); <c>params.pool</c> is the id sent.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string StorageImportNotFound = "storage.import.not_found";

    /// <summary>ZFS cannot import the pool, usually because too many devices are missing; <c>params.name</c> and <c>params.state</c> say which and how.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageImportNotImportable = "storage.import.not_importable";

    /// <summary>A pool is imported read-write only after it was imported read-only and looked at; <c>params.name</c> is the pool.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageImportPreviewRequired = "storage.import.preview_required";

    /// <summary>Unknown plan action; <c>params.action</c> is the value sent.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StoragePlanActionInvalid = "storage.plan.action_invalid";

    /// <summary>A plan waited too long between being shown and being run; it must be shown again.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoragePlanExpired = "storage.plan.expired";

    /// <summary>The plan does not exist (any more), was run already or belongs to another user; it must be shown again.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string StoragePlanNotFound = "storage.plan.not_found";

    /// <summary>A disk changed after the plan was shown (serial, size, partitions or signatures); <c>params.disk</c> is its id.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoragePlanStale = "storage.plan.stale";

    /// <summary>The layout needs more or fewer disks; <c>params.layout</c>, <c>params.min</c> and <c>params.count</c> say how many.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StoragePoolDiskCount = "storage.pool.disk_count";

    /// <summary>A new pool needs the encryption question answered; <c>encryption</c> was missing.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StoragePoolEncryptionRequired = "storage.pool.encryption_required";

    /// <summary>A RAID-Z expansion of the pool is running; the next one can start when it is done. <c>params.name</c> is the pool.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoragePoolExpanding = "storage.pool.expanding";

    /// <summary>Unknown pool layout; <c>params.layout</c> is the value sent.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StoragePoolLayoutInvalid = "storage.pool.layout_invalid";

    /// <summary>Pool names start with a lowercase letter, then up to 31 lowercase letters, digits, <c>-</c> or <c>_</c>, and are not a ZFS keyword.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StoragePoolNameInvalid = "storage.pool.name_invalid";

    /// <summary>The typed name does not match the pool's name; <c>params.name</c> is the pool's name.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StoragePoolNameMismatch = "storage.pool.name_mismatch";

    /// <summary>
    /// ZFS did not answer a read a plan needs within <see cref="Storage.PlanReads.Limit"/>, or reported an error, so the
    /// plan cannot show what would change. A pool waiting for missing disks can block every <c>zpool</c> and <c>zfs</c> command.
    /// </summary>
    [ErrorStatus(HttpStatusCode.ServiceUnavailable)]
    public const string StorageZfsUnavailable = "storage.zfs.unavailable";

    /// <summary>
    /// The pool's I/O is suspended because too many of its disks are gone; destroying or exporting it now would wait in
    /// the kernel forever and block every other pool. <c>params.name</c> is the pool.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoragePoolSuspended = "storage.pool.suspended";

    /// <summary>
    /// Disks of the pool are gone, so a command that writes to all of them (destroy, export) would suspend it and block
    /// every other pool. <c>params.name</c> is the pool.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoragePoolDisksMissing = "storage.pool.disks_missing";

    /// <summary>A pool with this name exists already; <c>params.name</c> is the name.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoragePoolNameTaken = "storage.pool.name_taken";

    /// <summary>No imported pool has this name; <c>params.name</c> is the name.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string StoragePoolNotFound = "storage.pool.not_found";

    /// <summary>The pool has no <c>&lt;pool&gt;/pithyx</c> dataset (Pithyx did not create it, for example an imported pool), so Pithyx creates nothing on it; <c>params.pool</c> is its name.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoragePoolNotPrepared = "storage.pool.not_prepared";

    /// <summary>The pool is imported read-only and cannot be changed; import it read-write first. <c>params.name</c> is the pool.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoragePoolReadOnly = "storage.pool.read_only";

    /// <summary>Unknown schedule kind or frequency, or a scrub schedule for a pool that does not exist; <c>params.kind</c> and <c>params.frequency</c> are the values sent.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageScheduleInvalid = "storage.schedule.invalid";

    /// <summary>The pool has no running scrub to pause or stop; <c>params.pool</c> is its name.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageScrubNotRunning = "storage.scrub.not_running";

    /// <summary>The pool is being scrubbed already; <c>params.pool</c> is its name.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageScrubRunning = "storage.scrub.running";

    /// <summary>The dataset name typed to confirm a rollback does not match the dataset.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageSnapshotConfirmationMismatch = "storage.snapshot.confirmation_mismatch";

    /// <summary>No such dataset (any more); <c>params.dataset</c> is the name sent.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string StorageSnapshotDatasetNotFound = "storage.snapshot.dataset_not_found";

    /// <summary>A snapshot of this name exists already (two in the same second); <c>params.name</c> is its name.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageSnapshotExists = "storage.snapshot.exists";

    /// <summary>The snapshot has a hold and cannot be destroyed; <c>params.name</c> is its name.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageSnapshotHeld = "storage.snapshot.held";

    /// <summary>A rollback would destroy newer snapshots that the request did not list; <c>params.count</c> is how many there are.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageSnapshotNewerExist = "storage.snapshot.newer_exist";

    /// <summary>No snapshot of this name on the dataset; <c>params.name</c> is the name sent.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string StorageSnapshotNotFound = "storage.snapshot.not_found";

    /// <summary>Pithyx deletes only snapshots it took (D104); <c>params.name</c> is the snapshot's name.</summary>
    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string StorageSnapshotNotPithyx = "storage.snapshot.not_pithyx";

    /// <summary>Unknown or repeated schedule kind, or a count outside 1 to <c>params.max</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageSnapshotScheduleInvalid = "storage.snapshot.schedule_invalid";

    /// <summary>The pool has no device with this GUID; <c>params.vdev</c> is the GUID.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string StorageVdevNotFound = "storage.vdev.not_found";

    /// <summary>A volume size outside <c>params.minBytes</c> to <c>params.maxBytes</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageVolumeSizeInvalid = "storage.volume.size_invalid";

    /// <summary>A volume that is not sparse must fit the free space; <c>params.availableBytes</c> is what the pool has.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StorageVolumeTooLarge = "storage.volume.too_large";

    /// <summary>Only a single disk or a mirror takes a mirror disk; <c>params.vdev</c> is the vdev's name.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageVdevNotMirror = "storage.vdev.not_mirror";

    /// <summary>Only a raidz vdev can be expanded by a disk; <c>params.vdev</c> is the vdev's name.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StorageVdevNotRaidz = "storage.vdev.not_raidz";

    /// <summary>
    /// An image of a catalog version lacks one of the version's <c>architectures</c>; <c>params.path</c> is the JSON Pointer
    /// of the image in <c>index.json</c>, <c>params.architecture</c> the missing one.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string StoreCatalogArchitectureMissing = "store.catalog.architecture_missing";

    /// <summary>
    /// A version of an app in <c>index.json</c> has a lower <c>dataVersion</c> than an older version; <c>params.path</c>
    /// is its JSON Pointer, <c>params.dataVersion</c> its value and <c>params.previous</c> the older one.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string StoreCatalogDataVersionDecreased = "store.catalog.data_version_decreased";

    /// <summary>
    /// The catalog lists an app in <c>org.pithyx.*</c>, or calls itself so, without being the official catalog;
    /// <c>params.path</c> is the JSON Pointer, <c>params.id</c> the id.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string StoreCatalogIdReserved = "store.catalog.id_reserved";

    /// <summary>
    /// A file of the catalog (<c>params.file</c>: <c>catalog.json</c> or <c>index.json</c>) is not a JSON document in
    /// UTF-8, or an object in it has a key twice.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string StoreCatalogInvalidJson = "store.catalog.invalid_json";

    /// <summary>
    /// A value of <c>index.json</c> is not what the box expects: another catalog (<c>/catalog</c>), another channel
    /// (<c>/channel</c>) or another app's source folder; <c>params.path</c> is its JSON Pointer, <c>params.value</c> and
    /// <c>params.expected</c> the values.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string StoreCatalogMismatch = "store.catalog.mismatch";

    /// <summary>
    /// A pull request to a catalog breaks a rule of <c>catalog.v1.rules.json</c>; <c>params.rule</c> names it,
    /// <c>params.path</c> the file or folder where it applies, and the other params depend on the rule.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StoreCatalogRuleViolation = "store.catalog.rule_violation";

    /// <summary>
    /// A file of the catalog (<c>params.file</c>) breaks its JSON Schema in <c>sdk/schema</c>; <c>params.path</c> is the
    /// JSON Pointer of the value (of the missing or unknown field for <c>required</c> and <c>additionalProperties</c>),
    /// <c>params.keyword</c> the schema keyword it fails.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string StoreCatalogSchemaViolation = "store.catalog.schema_violation";

    /// <summary>
    /// The catalog's <c>index.json</c> is older than one the box verified before (<c>params.sequence</c> below
    /// <c>params.known</c>), so it could be a replay; the box keeps its last verified copy.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string StoreCatalogSequenceOld = "store.catalog.sequence_old";

    /// <summary>
    /// The signature <c>index.json.sig</c> does not prove the index; <c>params.reason</c> is <c>missing</c>,
    /// <c>malformed</c>, <c>untrusted</c> (no signature by a key the box trusts for its channel) or <c>mismatch</c> (a
    /// trusted key's signature does not match the bytes). The box keeps its last verified copy.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string StoreCatalogSignatureInvalid = "store.catalog.signature_invalid";

    /// <summary>
    /// A file of the catalog (<c>params.file</c>) has a format version this box does not read (<c>params.version</c>,
    /// <c>params.supported</c>).
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string StoreCatalogVersionUnsupported = "store.catalog.version_unsupported";

    /// <summary>A sync of the catalog runs already; <c>params.catalog</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoreCatalogBusy = "store.catalog.busy";

    /// <summary>The project's catalogs (official and community) cannot be removed, only switched off.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoreCatalogBuiltIn = "store.catalog.built_in";

    /// <summary>A catalog with this URL or id is there already; <c>params.catalog</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string StoreCatalogExists = "store.catalog.exists";

    /// <summary>No catalog of the box has this id (or it is switched off); <c>params.catalog</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string StoreCatalogNotFound = "store.catalog.not_found";

    /// <summary>
    /// The box could not fetch the catalog; <c>params.reason</c> is <c>timeout</c>, <c>auth</c> (the repository or the
    /// deploy key was refused), <c>host_key</c> (the server's key differs from the pinned one), <c>branch</c> (the branch
    /// of the channel does not exist yet) or <c>failed</c>. The box keeps its last verified copy.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string StoreCatalogUnreachable = "store.catalog.unreachable";

    /// <summary>
    /// The catalog URL is not one the box fetches: <c>params.reason</c> is <c>scheme</c> (only https:// and SSH as
    /// git@host:path or ssh://), <c>host</c> or <c>path</c>.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string StoreCatalogUrlInvalid = "store.catalog.url_invalid";

    /// <summary>The catalog has no such app or version for this box; <c>params.id</c> and <c>params.version</c> name it.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string StoreAppNotFound = "store.app.not_found";

    /// <summary>
    /// A file of the catalog's copy does not match the SHA-256 or size its index names (<c>params.path</c>), or a
    /// package does not hold what the index says about it.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string StorePackageHashMismatch = "store.package.hash_mismatch";

    /// <summary>The backup does not hold a part that should be restored; <c>params.category</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string SystemBackupCategoryMissing = "system.backup.category_missing";

    /// <summary>The file is no Pithyx configuration backup, or it is damaged.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string SystemBackupInvalid = "system.backup.invalid";

    /// <summary>The backup password is wrong.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string SystemBackupPasswordWrong = "system.backup.password_wrong";

    /// <summary>The checked backup is gone: it expired after 15 minutes, another one was checked, or the daemon restarted.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string SystemBackupRestoreExpired = "system.backup.restore_expired";

    /// <summary>The restore would leave the database inconsistent; nothing was changed.</summary>
    [ErrorStatus(HttpStatusCode.InternalServerError)]
    public const string SystemBackupRestoreFailed = "system.backup.restore_failed";

    /// <summary>Another restore is running.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string SystemBackupRestoreRunning = "system.backup.restore_running";

    /// <summary>The file is larger than any configuration backup; <c>params.maxMb</c> is the limit.</summary>
    [ErrorStatus(HttpStatusCode.RequestEntityTooLarge)]
    public const string SystemBackupTooLarge = "system.backup.too_large";

    /// <summary>A newer Pithyx created the backup; <c>params.version</c> is its version. Update first.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string SystemBackupTooNew = "system.backup.too_new";

    [ErrorStatus(HttpStatusCode.InternalServerError)]
    public const string SystemInternalUnexpected = "system.internal.unexpected";

    [ErrorStatus(HttpStatusCode.Forbidden)]
    public const string SystemOriginForbidden = "system.origin.forbidden";

    /// <summary>A support bundle is being made already (D412).</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string SystemSupportBusy = "system.support.busy";

    /// <summary>The support bundle is gone: it expired after an hour, a newer one replaced it, or the daemon restarted.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string SystemSupportNotFound = "system.support.not_found";

    /// <summary>The system disk has too little free space for the bundle; <c>params.neededBytes</c>, <c>params.availableBytes</c>.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string SystemSupportNoSpace = "system.support.no_space";

    /// <summary>Applying a time setting failed; <c>params.command</c> and <c>params.exitCode</c> say which command.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string SystemTimeApplyFailed = "system.time.apply_failed";

    /// <summary>A time server is neither a host name nor an address; <c>params.server</c> is the first such entry.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string SystemTimeServerInvalid = "system.time.server_invalid";

    /// <summary>More time servers than the daemon configures; <c>params.max</c> is the limit.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string SystemTimeServersTooMany = "system.time.servers_too_many";

    /// <summary>The system does not know the time zone; <c>params.zone</c> is the name that was sent.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string SystemTimeZoneInvalid = "system.time.zone_invalid";

    /// <summary>A UPS setting is out of range or malformed; <c>params.field</c> names it (mode, host, port, name, username, password, batteryLow or runtimeLow).</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string SystemUpsInvalid = "system.ups.invalid";

    /// <summary>A UPS on USB needs the NUT server, which is not installed on this machine.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string SystemUpsUnavailable = "system.ups.unavailable";

    /// <summary>The uploaded certificate has not started yet or has ended; <c>params.notAfter</c> is its end.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string TlsCustomExpired = "tls.custom.expired";

    /// <summary>The uploaded certificate is no PEM certificate, is empty or larger than 64 KiB.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string TlsCustomInvalid = "tls.custom.invalid";

    /// <summary>The uploaded key is unreadable, encrypted or does not belong to the certificate.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string TlsCustomKeyMismatch = "tls.custom.key_mismatch";

    /// <summary>No issued certificate has this number; <c>params.id</c> is the number asked for.</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string TlsIssuedNotFound = "tls.issued.not_found";

    /// <summary><c>params.name</c> is no DNS name (a leading <c>*.</c> needs two labels after it) and no IP address.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string TlsNameInvalid = "tls.name.invalid";

    /// <summary><c>params.name</c> lies outside what the box's certificate authority may sign (its Name Constraints).</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string TlsNameNotPermitted = "tls.name.not_permitted";

    /// <summary>A certificate needs at least one name.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string TlsNamesMissing = "tls.names.missing";

    /// <summary>More names than allowed; <c>params.max</c> is the limit.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string TlsNamesTooMany = "tls.names.too_many";

    /// <summary>The validity is outside <c>params.min</c> to <c>params.max</c> days.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string TlsValidityOutOfRange = "tls.validity.out_of_range";

    /// <summary>
    /// The update cannot be applied: the step <c>params.step</c> failed with <c>params.command</c> and
    /// <c>params.exitCode</c>. When it failed after the snapshot, the box rolled back to it.
    /// </summary>
    [ErrorStatus(HttpStatusCode.InternalServerError)]
    public const string UpdateApplyFailed = "update.apply.failed";

    /// <summary>An update or a rollback of the system runs already; one at a time.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UpdateApplyRunning = "update.apply.running";

    /// <summary><c>channel.json</c> of the update source does not match its schema.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string UpdateChannelInvalid = "update.channel.invalid";

    /// <summary><c>channel.json</c> is for <c>params.channel</c>, the box reads <c>params.expected</c>.</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string UpdateChannelMismatch = "update.channel.mismatch";

    /// <summary>
    /// The update source served an older <c>channel.json</c> (<c>params.sequence</c>) than the box saw before
    /// (<c>params.known</c>); the box keeps what it knows.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string UpdateChannelSequenceOld = "update.channel.sequence_old";

    /// <summary>
    /// <c>channel.json.sig</c> does not prove the channel; <c>params.reason</c> is <c>missing</c>, <c>malformed</c>,
    /// <c>untrusted</c> or <c>mismatch</c>.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string UpdateChannelSignatureInvalid = "update.channel.signature_invalid";

    /// <summary>The downloaded update file is not the one <c>channel.json</c> names (size or SHA-256).</summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string UpdateDownloadMismatch = "update.download.mismatch";

    /// <summary>The update file is for <c>params.architecture</c>, the box is <c>params.box</c>.</summary>
    [ErrorStatus(HttpStatusCode.UnprocessableEntity)]
    public const string UpdateFileArchitecture = "update.file.architecture";

    /// <summary>
    /// The update file is for the channel <c>params.channel</c>; a box on <c>params.boxChannel</c> takes only stable files
    /// there. Switch the channel in Settings to install a beta file.
    /// </summary>
    [ErrorStatus(HttpStatusCode.UnprocessableEntity)]
    public const string UpdateFileChannel = "update.file.channel";

    /// <summary>A file of the update (<c>params.path</c>) differs from the size or SHA-256 its manifest names.</summary>
    [ErrorStatus(HttpStatusCode.UnprocessableEntity)]
    public const string UpdateFileHashMismatch = "update.file.hash_mismatch";

    /// <summary>The update file is not a <c>.pithyxupdate</c>, or its manifest does not match the schema.</summary>
    [ErrorStatus(HttpStatusCode.UnprocessableEntity)]
    public const string UpdateFileInvalid = "update.file.invalid";

    /// <summary>
    /// The update file needs at least <c>params.minimum</c> installed, the box has <c>params.installed</c>; install a
    /// version in between first.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UpdateFileMinimum = "update.file.minimum";

    /// <summary>A file the manifest names (<c>params.path</c>) is missing from the update.</summary>
    [ErrorStatus(HttpStatusCode.UnprocessableEntity)]
    public const string UpdateFileMissingEntry = "update.file.missing_entry";

    /// <summary>No uploaded update file waits for its installation (it expired or was replaced).</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string UpdateFileNotFound = "update.file.not_found";

    /// <summary>
    /// The update file brings <c>params.version</c>, the box has <c>params.installed</c>; an older or the same version
    /// comes back only through a rollback.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UpdateFileOlder = "update.file.older";

    /// <summary>
    /// <c>manifest.json.sig</c> does not prove the update file; <c>params.reason</c> is <c>missing</c>, <c>malformed</c>,
    /// <c>untrusted</c> or <c>mismatch</c>.
    /// </summary>
    [ErrorStatus(HttpStatusCode.UnprocessableEntity)]
    public const string UpdateFileSignatureInvalid = "update.file.signature_invalid";

    /// <summary>The update file is larger than <c>params.limit</c> bytes.</summary>
    [ErrorStatus(HttpStatusCode.RequestEntityTooLarge)]
    public const string UpdateFileTooLarge = "update.file.too_large";

    /// <summary>The update file holds an entry its manifest does not name (<c>params.path</c>).</summary>
    [ErrorStatus(HttpStatusCode.UnprocessableEntity)]
    public const string UpdateFileUnexpectedEntry = "update.file.unexpected_entry";

    /// <summary>No newer version is offered on the box's channel.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UpdateNoneAvailable = "update.none.available";

    /// <summary>The typed version (<c>params.typed</c>) is not the snapshot's version (<c>params.version</c>).</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string UpdateRollbackUnconfirmed = "update.rollback.unconfirmed";

    /// <summary>The snapshot <c>params.snapshot</c> does not exist (any more).</summary>
    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string UpdateSnapshotNotFound = "update.snapshot.not_found";

    /// <summary>
    /// An update source file (<c>pithyx-source.json</c>, D339) does not pass its check; <c>params.reason</c> is <c>json</c>
    /// (not JSON, or larger than 64 KB), <c>url</c> (not https or without <c>{channel}</c>), <c>schema</c> (a missing,
    /// unknown or malformed field, or a public key that is not 32 bytes) or <c>duplicate_key</c>.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string UpdateSourceInvalid = "update.source.invalid";

    /// <summary>
    /// The update source cannot be reached; <c>params.reason</c> is <c>network</c>, <c>status</c> (with
    /// <c>params.status</c>), <c>timeout</c> or <c>missing</c> (the channel has no <c>channel.json</c> yet). The box keeps
    /// what it knew.
    /// </summary>
    [ErrorStatus(HttpStatusCode.BadGateway)]
    public const string UpdateSourceUnreachable = "update.source.unreachable";

    /// <summary>
    /// The system disk has <c>params.free</c> bytes free, the update needs <c>params.needed</c> for the snapshot and the
    /// packages.
    /// </summary>
    [ErrorStatus(HttpStatusCode.InsufficientStorage)]
    public const string UpdateSpaceInsufficient = "update.space.insufficient";

    /// <summary>
    /// This machine is not a Pithyx box installed by the installer (root on btrfs in <c>@</c> on the system array), so
    /// nothing installs or rolls back here; <c>params.reason</c> says what is missing. Development machines show it.
    /// </summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UpdateSystemUnsupported = "update.system.unsupported";


    /// <summary>The Linux account of a user cannot be created; <c>params.reason</c> is <c>name_taken</c> (a system account has the name), <c>uid_taken</c> or <c>command_failed</c>.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UsersAccountRefused = "users.account.refused";

    /// <summary>Every gid of the group range (30000 to 39999) has been given out once.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UsersGidExhausted = "users.gid.exhausted";

    /// <summary>The built-in group <c>users</c> holds every user; it cannot be renamed, deleted or given members.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UsersGroupBuiltin = "users.group.builtin";

    /// <summary>A group description is longer than <c>params.max</c> characters or has line breaks.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string UsersGroupDescriptionInvalid = "users.group.description_invalid";

    /// <summary>A group with this name exists; <c>params.name</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UsersGroupExists = "users.group.exists";

    /// <summary>A group name is not a valid Linux group name: lowercase letters, digits, underscores and hyphens, starting with a letter or underscore, at most 32 characters.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string UsersGroupNameInvalid = "users.group.name_invalid";

    /// <summary>The group name belongs to the system or to Pithyx; <c>params.name</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.BadRequest)]
    public const string UsersGroupNameReserved = "users.group.name_reserved";

    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string UsersGroupNotFound = "users.group.not_found";

    /// <summary>The Linux group cannot be created; <c>params.name</c> is the group, <c>params.reason</c> <c>name_taken</c> (a system group has the name), <c>gid_taken</c> or <c>command_failed</c>.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UsersGroupRefused = "users.group.refused";

    /// <summary>Every uid of the user range (20000 to 29999) has been given out once.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UsersUidExhausted = "users.uid.exhausted";

    /// <summary>A user with this name exists; <c>params.username</c> names it.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UsersUserExists = "users.user.exists";

    /// <summary>The last administrator can neither be deleted nor lose the right.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UsersUserLastAdmin = "users.user.last_admin";

    [ErrorStatus(HttpStatusCode.NotFound)]
    public const string UsersUserNotFound = "users.user.not_found";

    /// <summary>An administrator tried to delete their own account.</summary>
    [ErrorStatus(HttpStatusCode.Conflict)]
    public const string UsersUserSelf = "users.user.self";

    /// <summary>All codes with their HTTP status, ordered by code.</summary>
    public static FrozenDictionary<string, HttpStatusCode> All { get; } = typeof(ErrorCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.IsLiteral)
        .ToFrozenDictionary(
            field => (string)field.GetRawConstantValue()!,
            field => field.GetCustomAttribute<ErrorStatusAttribute>()?.Status
                ?? throw new InvalidOperationException($"{field.Name} has no [ErrorStatus]."));

    public static HttpStatusCode StatusOf(string code) =>
        All.TryGetValue(code, out var status) ? status : throw new ArgumentException($"Unknown error code {code}.", nameof(code));
}
