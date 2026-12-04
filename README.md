# Employee API on AWS

Production-oriented reference solution for an ASP.NET Core 8 Employee CRUD API on EKS, with PostgreSQL on RDS, ECR, Terraform remote state, GitHub Actions OIDC, and deployment smoke tests.

> **Runtime lifecycle:** .NET 8 support ended in November 2026. This project targets .NET 8 as requested; use a supported .NET LTS before adopting it for a new production service.

## Architecture

```mermaid
flowchart LR
  Dev[GitHub Actions] -->|OIDC| Role[GitHub deploy IAM role]
  Role --> TF[Terraform]
  TF --> State[(S3 state + DynamoDB lock)]
  TF --> VPC[VPC: public/private subnets + NAT]
  TF --> EKS[EKS cluster + managed nodes]
  TF --> ECR[ECR repository]
  TF --> RDS[(RDS PostgreSQL)]
  TF --> CW[CloudWatch log group]
  Dev -->|build, push| ECR
  Dev -->|kubectl via OIDC| EKS
  EKS --> API[Employee API pods]
  API -->|EKS Pod Identity| SM[Secrets Manager: app DB credentials]
  MIG[Migration Job] -->|separate Pod Identity role| ADMIN[Secrets Manager: RDS admin credentials]
  MIG -->|migrations + grants| RDS
  API -->|TLS / PostgreSQL| RDS
  EKS -->|control plane logs| CW
```

### Repository layout

```text
.
├── .github/workflows/
│   ├── deploy.yml
│   ├── deploy-environment.yml
│   └── terraform-destroy.yml
├── app/
│   ├── Employee.Api/
│   └── Employee.Api.Tests/
├── deploy/kubernetes/
├── terraform/
│   ├── bootstrap/              # S3/DynamoDB + GitHub OIDC deploy role
│   ├── environments/{dev,qa,prod}/
│   └── modules/{network,ecr,eks,database}/
├── Dockerfile
└── README.md
```

## AWS and GitHub bootstrap

Terraform cannot use a remote state bucket that does not exist yet, and GitHub needs an AWS role before it can request an OIDC session. Bootstrap these once from a trusted administrator workstation:

Run the interactive [AWS OIDC bootstrap script](./scripts/bootstrap-aws-github-oidc.sh) from Bash to create the OIDC provider, IAM role, S3 state bucket, and DynamoDB lock table, then optionally set GitHub repository variables using `gh`. Bootstrap state remains local because this stack creates its own backend; the Dev/QA/Prod workload state uses S3 and DynamoDB locking. For all prerequisites, step-by-step CLI commands, workflow behavior, and troubleshooting, see [AWS OIDC setup for GitHub Actions](./docs/aws-github-oidc-setup.md).

1. Create or select an AWS account and region. Ensure the account has an IAM OIDC provider for `token.actions.githubusercontent.com` (the bootstrap Terraform creates it; import an existing provider rather than attempting to create a duplicate).
2. Set up AWS CLI credentials with permission to create the state bucket, lock table, IAM OIDC provider and deploy role.
3. Create `terraform/bootstrap/terraform.tfvars` from `terraform/bootstrap/terraform.tfvars.example`. From the repository root, initialize local state and apply the bootstrap. The bucket name must be globally unique. Bootstrap state is local; store and back it up securely:
   ```powershell
   terraform -chdir=terraform/bootstrap init -backend=true
   terraform -chdir=terraform/bootstrap apply -var-file=terraform.tfvars
   ```
4. Copy the bootstrap outputs into GitHub repository **Variables**: `AWS_ROLE_ARN`, `AWS_REGION`, `TF_STATE_BUCKET`, and `TF_LOCK_TABLE`. These are the one-time OIDC/backend bootstrap values, not Terraform workload outputs. Do not add AWS access keys.
5. In GitHub repository **Settings → Environments**, create `dev`, `qa`, and `prod`. Add required reviewers to `prod`; use branch restrictions for production.
6. For local CLI work, copy the matching `backend.hcl.example` to `backend.hcl` and replace its bucket and region values. CI passes the bootstrap bucket/table and environment-specific state key directly at `terraform init`.

The bootstrap deploy role is intentionally used only by the workflow. Review its IAM policy and reduce permissions for your organization before production use. Protect the default branch and GitHub workflow changes: the role can create and modify AWS resources. The GitHub OIDC trust subject is restricted to this repository.

## Deploy

- Push to `main` or run **Deploy** manually. The workflow tests the API, applies Dev infrastructure, builds and pushes an image, deploys and smoke-tests Dev, then repeats for QA. Production is a separate final job and waits on the `prod` GitHub Environment approval.
- Each environment's Terraform outputs are read directly from that environment's `terraform output -json` and passed as job outputs to the image and deployment jobs. Cluster name, region, ECR URL, database secret ARN, and IAM role information are not copied into workflow files.
- The RDS-managed master password is stored by AWS in Secrets Manager and is used only by the migration Job. The API receives a separate generated database login secret with only CRUD privileges. Each workload reads its secret using a distinct EKS Pod Identity role; secret values are not emitted as Terraform outputs or Kubernetes Secret values.
- PostgreSQL uses port `5432`; Terraform sets the RDS port explicitly and uses the RDS instance port in the application credentials secret. The migration job treats Terraform's `DB_NAME` as authoritative even if the RDS-managed secret contains another database name; missing host and port values fall back to the application credentials secret, and an omitted port otherwise defaults to PostgreSQL's standard port.
- Terraform remote state uses S3 versioning, encryption, public-access blocking, and DynamoDB locking. Each environment has its own state key.
- Use the **Destroy environment** workflow only when intentionally tearing down an environment. It is manual, requires the environment name as confirmation, and is subject to that GitHub Environment's protection rules. It is never a post-deployment step.

## Local development

Requirements: .NET 8 SDK, Docker, and a local PostgreSQL instance.

```powershell
$env:ConnectionStrings__Default = "Host=localhost;Port=5432;Database=employees;Username=postgres;Password=postgres"
dotnet restore .\app\Employee.Api\Employee.Api.csproj
dotnet test .\app\Employee.Api.Tests\Employee.Api.Tests.csproj
dotnet run --project .\app\Employee.Api\Employee.Api.csproj
```

Swagger is available at `/swagger` in Development. Liveness is `/health/live`; readiness (including PostgreSQL) is `/health/ready`.

## Infrastructure and operations

Terraform workloads live in `terraform/environments/{dev,qa,prod}` and use shared modules. Dev/QA default to one NAT gateway; Prod defaults to one per AZ. Review estimated AWS costs (especially EKS, NAT gateways, and RDS) before applying. Configure environment-specific instance sizing and backup retention in each `terraform.tfvars`.

RDS is private, encrypted, and not publicly accessible. EKS worker nodes and the database use private subnets. The Kubernetes deployment uses readiness/liveness probes, resource requests/limits, a non-root container, and Pod Identity service accounts. EKS control-plane logs are sent to CloudWatch. API logs and OpenTelemetry traces/metrics are emitted to stdout; connect a collector/exporter to route telemetry to your preferred CloudWatch/X-Ray setup. The API Service is internal-only (`ClusterIP`); add authentication and a TLS-terminating ingress before exposing it beyond a trusted cluster network.

The workflow builds an immutable image tag from the commit SHA and workflow run/attempt, so retries do not collide. ECR retains the newest 50 tagged images per environment. The migration Job runs before the API rollout; if it fails or times out, the workflow prints the Job description, pod events, and recent container logs to help diagnose the cause. Smoke tests check readiness and the Swagger document, then exercise create/read/delete. If a smoke test fails, the workflow identifies the failing request and prints the response body and up to 2,000 lines of API pod logs. Unhandled API exceptions are logged with their stack trace to pod stdout while clients receive a generic 500 response. Database migrations should be reviewed and tested as part of normal release practice.

## Security notes

- Pin GitHub Actions to reviewed commit SHAs in production; the example uses major-version tags for readability.
- Add GitHub Environment required reviewers and restrict deployment branches, especially for Prod.
- Keep bootstrap state and Terraform state access restricted. State contains infrastructure metadata even though database credentials are not output.
- Set alerting, RDS backup retention, deletion protection, EKS capacity, and organizational tagging to meet your service's SLO and compliance requirements.
- Do not use the example bootstrap IAM policy unchanged for a regulated or multi-account production deployment. Prefer a reviewed, least-privilege role and account separation.
