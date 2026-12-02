output "aws_role_arn" {
  value       = aws_iam_role.github_deploy.arn
  description = "Set this once as the GitHub repository variable AWS_ROLE_ARN."
}

output "aws_region" {
  value = var.aws_region
}

output "state_bucket" {
  value = aws_s3_bucket.terraform_state.id
}

output "lock_table" {
  value = aws_dynamodb_table.terraform_locks.name
}
