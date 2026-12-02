variable "environment" {
  type = string
  validation {
    condition     = contains(["dev", "qa", "prod"], var.environment)
    error_message = "environment must be dev, qa, or prod."
  }
}
variable "aws_region" { type = string }
variable "github_actions_role_arn" { type = string }
variable "cluster_endpoint_public_access_cidrs" {
  type        = list(string)
  description = "Temporary GitHub runner egress CIDR (/32) passed by CI for EKS access."
  validation {
    condition     = length(var.cluster_endpoint_public_access_cidrs) > 0
    error_message = "Specify one or more trusted CIDRs. CI supplies the current runner /32."
  }
}
variable "cluster_version" { type = string }
variable "vpc_cidr" { type = string }
variable "public_subnet_cidrs" { type = list(string) }
variable "private_subnet_cidrs" { type = list(string) }
variable "nat_gateway_count" { type = number }
variable "node_instance_types" { type = list(string) }
variable "node_desired_size" { type = number }
variable "node_min_size" { type = number }
variable "node_max_size" { type = number }
variable "database_name" { type = string }
variable "database_instance_class" { type = string }
variable "database_allocated_storage" { type = number }
variable "database_engine_version" { type = string }
variable "database_multi_az" { type = bool }
variable "database_backup_retention_period" { type = number }
variable "database_deletion_protection" { type = bool }
variable "database_final_snapshot_identifier" { type = string }
variable "tags" { type = map(string) }
