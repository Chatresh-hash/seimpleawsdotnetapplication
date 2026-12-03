# AWS OIDC setup for GitHub Actions

This repository uses GitHub's OIDC identity token to let GitHub Actions assume an AWS IAM role. It does not store long-lived AWS access keys in GitHub.

The quickest path is the interactive first-run script [`scripts/bootstrap-aws-github-oidc.sh`](../scripts/bootstrap-aws-github-oidc.sh). Run it from Bash (Linux, macOS, WSL, or Git Bash) on a machine with AWS CLI, Terraform, and credentials already configured. It calls AWS CLI to verify the account and check for an existing GitHub OIDC provider, runs the bootstrap Terraform, prints the GitHub variables, and can set them with `gh` if GitHub CLI is authenticated.

For example:

```bash
export AWS_PROFILE=terraform-bootstrap
export AWS_REGION=us-east-1
export GITHUB_OWNER=your-github-owner
export GITHUB_REPOSITORY=your-repository-name
export TF_STATE_BUCKET=globally-unique-terraform-state-bucket
bash scripts/bootstrap-aws-github-oidc.sh
```

The script pauses for explicit `APPLY` confirmation after displaying the Terraform plan. It deliberately stops if an OIDC provider or local bootstrap state already exists; review the existing ownership and follow the import/state-migration instructions below rather than creating duplicate AWS resources or overwriting state.

## Can Terraform create the OIDC integration?

Yes. The one-time Terraform bootstrap in `terraform/bootstrap` creates:

- The AWS IAM OIDC provider for `token.actions.githubusercontent.com`.
- The GitHub Actions IAM role and its trust policy.
- The encrypted/versioned Terraform state bucket and DynamoDB lock table.

The first bootstrap cannot run using that new GitHub role: the provider and role do not exist yet. Run bootstrap once from a trusted workstation or a separately authenticated administrative pipeline with AWS credentials that can create IAM, S3, and DynamoDB resources. Afterward, the regular GitHub Actions workflow uses OIDC to run Terraform.

Manually creating the provider and role in the AWS console is optional, not required. If the AWS account already has the GitHub OIDC provider, do not create a duplicate. Either leave it managed by its current owner and adapt the bootstrap configuration, or import it into the bootstrap Terraform state as described below.

## 1. Prepare AWS and GitHub

1. Select the AWS account and region where the environments will run.
2. Confirm the GitHub owner/organization and repository name. The trust policy uses the exact pair, including capitalization.
3. Use an AWS CLI profile with administrative bootstrap permissions. For example, in PowerShell:

   ```powershell
   aws configure --profile terraform-bootstrap
   $env:AWS_PROFILE = "terraform-bootstrap"
   aws sts get-caller-identity
   ```

   `aws sts get-caller-identity` should show the intended AWS account. Do not put these administrator credentials in the repository or GitHub.
4. Either run the Bash bootstrap script above, or from the repository root copy `terraform/bootstrap/terraform.tfvars.example` to `terraform/bootstrap/terraform.tfvars` and set:

   - `aws_region`
   - `state_bucket_name` (globally unique S3 bucket name)
   - `owner` (GitHub organization or user)
   - `repository` (repository name)

   `terraform.tfvars` is ignored by Git. Do not commit it.

## 2. Check whether the AWS OIDC provider already exists

Run:

```powershell
aws iam list-open-id-connect-providers `
  --query "OpenIDConnectProviderList[?contains(Arn, 'token.actions.githubusercontent.com')].Arn" `
  --output text
```

- If no ARN is returned, continue to Step 3; bootstrap will create the provider.
- If an ARN is returned, AWS already has this account-wide provider. Do not apply a second provider with the same URL.
- If the existing provider is already managed by another Terraform state, keep its ownership there and adjust `terraform/bootstrap` so it uses that provider rather than creating another one.
- If this bootstrap state is to become the owner of the existing provider, first confirm it is not already tracked by another state. Import changes Terraform state ownership; coordinate with the current owner before proceeding. From the repository root, initialize the local bootstrap state and import the provider before planning. Use the exact ARN returned above:

  ```powershell
  terraform -chdir=terraform/bootstrap init
  terraform -chdir=terraform/bootstrap state list
  terraform -chdir=terraform/bootstrap import -var-file=terraform.tfvars aws_iam_openid_connect_provider.github arn:aws:iam::123456789012:oidc-provider/token.actions.githubusercontent.com
  terraform -chdir=terraform/bootstrap plan -var-file=terraform.tfvars
  ```

  Run the import only if `state list` does not already show `aws_iam_openid_connect_provider.github`. The import ID is the IAM OIDC provider ARN, not its URL. Replace `123456789012` with the 12-digit account ID from your actual provider ARN. Review the plan before applying; Terraform may update provider settings to match configuration.

## 3. Run the one-time Terraform bootstrap

If you are not using the script, run these commands from the repository root:

```powershell
terraform -chdir=terraform/bootstrap init -backend=false
terraform -chdir=terraform/bootstrap fmt -check
terraform -chdir=terraform/bootstrap validate
terraform -chdir=terraform/bootstrap plan `
  -var-file=terraform.tfvars `
  -out=bootstrap.tfplan
terraform -chdir=terraform/bootstrap apply bootstrap.tfplan
```

Review the plan before applying. The bootstrap deliberately has **no remote backend block**: its first apply creates the S3 bucket and DynamoDB table that the workload backend needs. Keep `terraform/bootstrap/terraform.tfstate` local, back it up securely, and restrict access; it contains AWS infrastructure metadata. The workload state (Dev/QA/Prod) uses the S3 backend and DynamoDB lock. The S3 bucket has `prevent_destroy` enabled.

Do not run `terraform init -migrate-state` or pass S3 backend arguments in `terraform/bootstrap`. That would change the bootstrap backend configuration and produce a backend reinitialization error unless the bootstrap config itself declares an S3 backend. The workflow initializes only `terraform/workload` with the remote backend.

The bootstrap creates a deployment role whose trust policy accepts OIDC tokens only when the audience is `sts.amazonaws.com` and the GitHub subject is one of:

```text
repo:<owner>/<repository>:environment:dev
repo:<owner>/<repository>:environment:qa
repo:<owner>/<repository>:environment:prod
```

The job must use the corresponding GitHub Environment for this trust policy to match.

## 4. Copy the bootstrap outputs to GitHub repository variables

Read the generated values:

```powershell
terraform -chdir=terraform/bootstrap output -raw aws_role_arn
terraform -chdir=terraform/bootstrap output -raw aws_region
terraform -chdir=terraform/bootstrap output -raw state_bucket
terraform -chdir=terraform/bootstrap output -raw lock_table
```

In GitHub, open **Repository → Settings → Secrets and variables → Actions → Variables** and create these repository variables:

| Variable            | Value                             |
| ------------------- | --------------------------------- |
| `AWS_ROLE_ARN`    | `aws_role_arn` bootstrap output |
| `AWS_REGION`      | `aws_region` bootstrap output   |
| `TF_STATE_BUCKET` | `state_bucket` bootstrap output |
| `TF_LOCK_TABLE`   | `lock_table` bootstrap output   |

These are resource identifiers/configuration, not AWS access keys. The workflow reads them through `${{ vars.NAME }}`.

## 5. Create GitHub Environments

Open **Repository → Settings → Environments** and create environment names exactly:

- `dev`
- `qa`
- `prod`

For `prod`, add required reviewers and restrict deployment branches to the protected release branch (currently `main`). The reusable workflow sets `environment: ${{ inputs.environment }}` on AWS jobs. This both activates the GitHub approval rules and makes the OIDC subject match the AWS trust policy.

Protect `main`, require review for workflow/Terraform changes, and do not allow untrusted pull-request code to run jobs with AWS permissions.

## 6. How the GitHub Actions workflow assumes the role

The relevant configuration is already in `.github/workflows/deploy.yml` and `.github/workflows/deploy-environment.yml`:

```yaml
permissions:
  contents: read
  id-token: write

jobs:
  infrastructure:
    environment: dev
    steps:
      - uses: aws-actions/configure-aws-credentials@v4
        with:
          role-to-assume: ${{ vars.AWS_ROLE_ARN }}
          aws-region: ${{ vars.AWS_REGION }}
```

`id-token: write` lets the job request a short-lived GitHub OIDC token. `configure-aws-credentials` exchanges that token with AWS STS using `AssumeRoleWithWebIdentity`; it does not need `AWS_ACCESS_KEY_ID` or `AWS_SECRET_ACCESS_KEY`.

The same repository role is used for Dev, QA, and Prod in this sample. Its trust policy limits which repository/environment identities can assume it. Its IAM permissions are broad for a reference implementation; review and narrow them for your AWS organization, ideally with separate accounts/roles and plan/apply permissions.

## 7. How Terraform runs in the workflow

On a push to `main` (or **Actions → Deploy → Run workflow**), the workflow does the following for Dev, then QA, then Prod:

1. Runs the API tests.
2. Requests an OIDC token and assumes `AWS_ROLE_ARN`.
3. Sets Terraform variables from the GitHub repository variables.
4. Runs `terraform fmt -check`, initializes the S3 backend with the selected environment state key, then runs `terraform validate`.
5. Runs `terraform plan` using `terraform/environments/<environment>/terraform.tfvars`.
6. Runs `terraform apply` on that plan.
7. Exports `terraform output -json` as job outputs and passes the ECR URL, cluster name, region, database secret ARNs, and role ARNs to later jobs.
8. Builds/tests and pushes the image to ECR, deploys to EKS, and runs readiness/API smoke tests.

The state key is selected automatically:

```text
employee-api/dev/terraform.tfstate
employee-api/qa/terraform.tfstate
employee-api/prod/terraform.tfstate
```

The workflow supplies the backend bucket, lock table, region, and environment-specific key to `terraform init`; no per-environment backend edits are needed. Do not run `terraform init` against a different state key and apply from an unreviewed branch. Bootstrap state remains local at `terraform/bootstrap/terraform.tfstate`.

The current workflow runs plan and apply in the same AWS-enabled job, so Dev/QA apply automatically after validation and Prod is subject to its GitHub Environment protection. If you require a person to inspect the exact Terraform plan before apply, split plan and apply into separate jobs and transfer a saved plan artifact securely; do not treat a prior plan's text output as an apply plan.

### Fix: “Backend initialization required”

First identify which Terraform root produced the error:

- **`terraform/workload`** intentionally uses the S3 backend. Initialize it with the same bucket, key, region, and lock table used by the workflow. For an empty checkout/new remote state:

  ```bash
  terraform -chdir=terraform/workload init \
    -backend-config="bucket=${TF_STATE_BUCKET}" \
    -backend-config="key=employee-api/${ENVIRONMENT}/terraform.tfstate" \
    -backend-config="region=${AWS_REGION}" \
    -backend-config="dynamodb_table=${TF_LOCK_TABLE}" \
    -backend-config="encrypt=true"
  ```

  If you already have local workload state, back it up and use `-migrate-state` instead of `-reconfigure` to copy it to S3. Do not initialize a different environment key and apply.
- **`terraform/bootstrap`** intentionally uses local state and has no backend block. Run:

  ```bash
  terraform -chdir=terraform/bootstrap init -reconfigure
  terraform -chdir=terraform/bootstrap validate
  ```

  This assumes bootstrap state is local. If a previous attempt migrated bootstrap state to S3, stop and inspect/restore that state before reconfiguring; do not discard or overwrite it.

Do not use `terraform init -backend=false` followed by `plan`/`apply` in the workload root: it has an S3 backend configured and must be initialized with backend settings. Conversely, do not pass S3 backend settings to the bootstrap root.

## 8. Verify OIDC before enabling automatic deployment

1. Run **Actions → Deploy → Run workflow** from `main`.
2. Open the Dev run and confirm the `Configure AWS credentials` step succeeds.
3. Confirm `terraform init` uses the intended bucket and `employee-api/dev/terraform.tfstate`.
4. Confirm plan/apply, output export, ECR push, EKS rollout, and smoke-test steps succeed before relying on subsequent environments.
5. Confirm the Prod job waits for the `prod` environment reviewer before it starts.

Do not print the raw OIDC token or AWS credentials in workflow logs.

## Troubleshooting

| Error                                                       | Check                                                                                                                                            |
| ----------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------ |
| `Not authorized to perform sts:AssumeRoleWithWebIdentity` | Provider URL/client ID, role trust `aud`, exact `owner/repository`, and GitHub Environment name. The workflow job needs `id-token: write`. |
| `No OpenIDConnect provider found`                         | The provider must exist in the same AWS account as the assumed role and have audience `sts.amazonaws.com`.                                     |
| `EntityAlreadyExists` for the OIDC provider               | It already exists in this AWS account; import it into the intended Terraform state or configure bootstrap to use the existing provider.          |
| `AccessDenied` after assuming the role                    | Review the assumed role's IAM permissions for Terraform resources, state bucket, lock table, ECR push, and EKS access.                           |
| Terraform backend init cannot find the bucket/table         | Check `TF_STATE_BUCKET`, `TF_LOCK_TABLE`, `AWS_REGION`, and that bootstrap completed in the same AWS account.                              |
| Role trust subject does not match                           | Ensure the AWS job has `environment: dev`, `qa`, or `prod`; without a GitHub Environment, GitHub uses a different `sub` claim format.    |

## Tear down

Use the separate **Destroy environment** workflow only when intentionally deleting an environment. It requires a manual run and exact environment-name confirmation, and Prod still observes its GitHub Environment protection. It creates a final RDS snapshot; retain that snapshot and the bootstrap state bucket/table as required by your recovery policy.
