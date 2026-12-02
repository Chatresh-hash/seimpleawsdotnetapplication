variable "aws_region" {
  description = "AWS region used for the state bucket and workload."
  type        = string
}

variable "state_bucket_name" {
  description = "Globally unique S3 bucket name for Terraform state."
  type        = string
}

variable "owner" {
  description = "GitHub repository owner or organization."
  type        = string
}

variable "repository" {
  description = "GitHub repository name."
  type        = string
}

variable "deploy_role_name" {
  description = "IAM role assumed by GitHub Actions using OIDC."
  type        = string
  default     = "github-terraform-deploy"
}
