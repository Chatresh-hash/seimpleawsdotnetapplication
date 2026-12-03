#!/usr/bin/env bash
set -Eeuo pipefail

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
BOOTSTRAP_DIR="${ROOT_DIR}/terraform/bootstrap"

require_command() {
  if ! command -v "$1" >/dev/null 2>&1; then
    printf 'Required command not found: %s\n' "$1" >&2
    exit 1
  fi
}

prompt_value() {
  local variable_name="$1"
  local prompt_text="$2"
  local current_value="${!variable_name:-}"

  if [[ -z "$current_value" ]]; then
    read -r -p "${prompt_text}: " current_value
  fi
  if [[ -z "$current_value" ]]; then
    printf '%s is required.\n' "$variable_name" >&2
    exit 1
  fi
  printf -v "$variable_name" '%s' "$current_value"
}

require_command aws
require_command terraform

prompt_value AWS_REGION "AWS region (for example us-east-1)"
prompt_value GITHUB_OWNER "GitHub owner or organization"
prompt_value GITHUB_REPOSITORY "GitHub repository name"
prompt_value TF_STATE_BUCKET "Globally unique S3 state bucket name"

if [[ ! "$TF_STATE_BUCKET" =~ ^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]$ ]]; then
  printf 'Invalid S3 bucket name: use 3-63 lowercase letters, numbers, dots, or hyphens; start/end with a letter or number.\n' >&2
  exit 1
fi

TF_LOCK_TABLE="${TF_LOCK_TABLE:-terraform-state-lock}"
AWS_PROFILE_ARGS=()
if [[ -n "${AWS_PROFILE:-}" ]]; then
  AWS_PROFILE_ARGS=(--profile "$AWS_PROFILE")
fi

account_id="$(aws sts get-caller-identity "${AWS_PROFILE_ARGS[@]}" --query Account --output text)"
caller_arn="$(aws sts get-caller-identity "${AWS_PROFILE_ARGS[@]}" --query Arn --output text)"
printf 'Bootstrapping in AWS account %s using %s\n' "$account_id" "$caller_arn"

oidc_provider_arn="$(
  aws iam list-open-id-connect-providers "${AWS_PROFILE_ARGS[@]}" \
    --query "OpenIDConnectProviderList[?contains(Arn, 'token.actions.githubusercontent.com')].Arn | [0]" \
    --output text
)"
if [[ "$oidc_provider_arn" != "None" && -n "$oidc_provider_arn" ]]; then
  printf '\nGitHub OIDC provider already exists:\n  %s\n' "$oidc_provider_arn" >&2
  cat >&2 <<'MESSAGE'
To avoid duplicate providers, stop here. If this bootstrap Terraform state is
the agreed owner of the existing provider, initialize the local bootstrap
state and import this ARN as aws_iam_openid_connect_provider.github.
Otherwise adapt the bootstrap configuration to reference the provider managed
by its current owner. See docs/aws-github-oidc-setup.md.
MESSAGE
  exit 2
fi

if [[ -f "${BOOTSTRAP_DIR}/terraform.tfstate" ]]; then
  printf 'A local bootstrap state already exists. Do not initialize a fresh bootstrap blindly.\n' >&2
  printf 'Inspect and back up that state first; see docs/aws-github-oidc-setup.md.\n' >&2
  exit 2
fi

if aws s3api head-bucket "${AWS_PROFILE_ARGS[@]}" --bucket "$TF_STATE_BUCKET" >/dev/null 2>&1; then
  printf 'The requested S3 bucket already exists or is not accessible. Choose a new bucket name or inspect it before continuing: %s\n' "$TF_STATE_BUCKET" >&2
  exit 2
fi

export TF_VAR_aws_region="$AWS_REGION"
export TF_VAR_state_bucket_name="$TF_STATE_BUCKET"
export TF_VAR_owner="$GITHUB_OWNER"
export TF_VAR_repository="$GITHUB_REPOSITORY"
export TF_VAR_deploy_role_name="${DEPLOY_ROLE_NAME:-github-terraform-deploy}"

terraform -chdir="$BOOTSTRAP_DIR" init -backend=false
terraform -chdir="$BOOTSTRAP_DIR" fmt -check
terraform -chdir="$BOOTSTRAP_DIR" validate
terraform -chdir="$BOOTSTRAP_DIR" plan -out=bootstrap.tfplan
printf '\nReview the plan above. The next command applies it and creates AWS resources.\n'
read -r -p 'Apply this bootstrap plan? Type APPLY to continue: ' approval
if [[ "$approval" != "APPLY" ]]; then
  printf 'Bootstrap cancelled; no resources were applied.\n'
  exit 1
fi
terraform -chdir="$BOOTSTRAP_DIR" apply bootstrap.tfplan

role_arn="$(terraform -chdir="$BOOTSTRAP_DIR" output -raw aws_role_arn)"
region_output="$(terraform -chdir="$BOOTSTRAP_DIR" output -raw aws_region)"
bucket_output="$(terraform -chdir="$BOOTSTRAP_DIR" output -raw state_bucket)"
lock_output="$(terraform -chdir="$BOOTSTRAP_DIR" output -raw lock_table)"

printf '\nBootstrap complete. Add these GitHub repository Actions variables:\n'
printf 'AWS_ROLE_ARN=%s\n' "$role_arn"
printf 'AWS_REGION=%s\n' "$region_output"
printf 'TF_STATE_BUCKET=%s\n' "$bucket_output"
printf 'TF_LOCK_TABLE=%s\n' "$lock_output"
printf '\nCreate GitHub Environments named dev, qa, and prod. Require approval for prod.\n'
printf 'Bootstrap state remains local at %s/terraform.tfstate; secure and back it up.\n' "$BOOTSTRAP_DIR"

if command -v gh >/dev/null 2>&1 && gh auth status >/dev/null 2>&1; then
  read -r -p 'Set the four repository variables now using GitHub CLI? [y/N] ' set_variables
  if [[ "$set_variables" =~ ^[Yy]$ ]]; then
    repository="${GITHUB_OWNER}/${GITHUB_REPOSITORY}"
    gh variable set AWS_ROLE_ARN --repo "$repository" --body "$role_arn"
    gh variable set AWS_REGION --repo "$repository" --body "$region_output"
    gh variable set TF_STATE_BUCKET --repo "$repository" --body "$bucket_output"
    gh variable set TF_LOCK_TABLE --repo "$repository" --body "$lock_output"
    printf 'GitHub repository variables configured for %s.\n' "$repository"
  fi
else
  printf 'Optional: install/authenticate GitHub CLI, or add these values under Settings > Secrets and variables > Actions > Variables.\n'
fi
