#!/usr/bin/env bash
set -euo pipefail
: "${FCM_TEST_POSTGRES:?Set FCM_TEST_POSTGRES to a disposable test database connection.}"
temp_dir=$(mktemp -d)
api_pid=
stop_api() {
  if [[ -n "$api_pid" ]]; then
    kill "$api_pid" 2>/dev/null || true
    wait "$api_pid" 2>/dev/null || true
    api_pid=
  fi
}
cleanup() {
  stop_api
  rm -rf -- "$temp_dir"
}
trap cleanup EXIT

export ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5186 Database__Migrate=true
export ConnectionStrings__Platform="$FCM_TEST_POSTGRES"
export Logging__LogLevel__Default=Warning
export Identity__PublicUrl=http://localhost:4200
export Identity__DataKey="$(openssl rand -base64 32)"
export Social__DataKey="$(openssl rand -base64 32)"
export Identity__Email__Mode=Pickup Identity__Email__PickupPath="$temp_dir/mail"
export Identity__RequireApproval=false
export Wallet__ChargeFeatures=false
export Identity__Bootstrap__AdminUsername=fixtureadmin
export Identity__Bootstrap__AdminPassword="$(openssl rand -hex 24)"

export FCM_TEST_IDENTITY_URL=http://localhost:5186
export FCM_TEST_IDENTITY_MAIL="$Identity__Email__PickupPath"
export FCM_TEST_IDENTITY_DB="$ConnectionStrings__Platform"
export FCM_TEST_IDENTITY_ADMIN_USERNAME="$Identity__Bootstrap__AdminUsername"
export FCM_TEST_IDENTITY_ADMIN_PASSWORD="$Identity__Bootstrap__AdminPassword"

set_fixture_super() {
  # Each suite uses a different authenticator so a previous suite cannot consume its current code.
  export Identity__Bootstrap__SuperUsername="fixturesuper-$1"
  export Identity__Bootstrap__SuperPassword="$(openssl rand -hex 24)"
  export Identity__Bootstrap__SuperTotpSecret="$(python3 -c 'import base64,secrets; print(base64.b32encode(secrets.token_bytes(20)).decode())')"
  export FCM_TEST_IDENTITY_SUPER_USERNAME="$Identity__Bootstrap__SuperUsername"
  export FCM_TEST_IDENTITY_SUPER_PASSWORD="$Identity__Bootstrap__SuperPassword"
  export FCM_TEST_IDENTITY_SUPER_TOTP="$Identity__Bootstrap__SuperTotpSecret"
}

start_api() {
  (
    cd backend/FriendsPlatform.Api/bin/Release/net10.0
    exec dotnet FriendsPlatform.Api.dll
  ) > "$temp_dir/api.log" 2>&1 &
  api_pid=$!

  for attempt in $(seq 1 60); do
    if curl --silent --fail --max-time 2 "$FCM_TEST_IDENTITY_URL/api/v1/health/ready" > /dev/null; then
      return
    fi
    if ! kill -0 "$api_pid" 2>/dev/null; then
      break
    fi
    sleep 1
  done
  tail -30 "$temp_dir/api.log"
  exit 1
}

set_fixture_super legacy
start_api
dotnet test FriendsPlatform.slnx -c Release --no-build

# Separate the suites' per-IP login budgets while retaining production rate limits.
stop_api
start_api
python3 deployment/smoke-social.py --api "$FCM_TEST_IDENTITY_URL"

# Reuse the upgraded fixture data under the V2 identity policy.
stop_api
export Identity__RequireApproval=true Wallet__ChargeFeatures=true FCM_TEST_V2_APPROVAL=true
set_fixture_super identity
start_api
dotnet test FriendsPlatform.slnx -c Release --no-build --filter 'FullyQualifiedName~VerifiedApprovalChangesTheSameSession|FullyQualifiedName~RotatesTrustedMobileTokens|FullyQualifiedName~LimitedAccountsCanOpenAndFollow|FullyQualifiedName~BrowserPushReceipts'
stop_api
set_fixture_super community
start_api
dotnet test FriendsPlatform.slnx -c Release --no-build --filter 'FullyQualifiedName~FriendsCanReadExploreAndRsvp'
