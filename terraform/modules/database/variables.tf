variable "name" { type = string }
variable "private_subnet_ids" { type = list(string) }
variable "vpc_id" { type = string }
variable "eks_node_security_group_id" { type = string }
variable "database_name" { type = string }
variable "instance_class" { type = string }
variable "allocated_storage" { type = number }
variable "database_engine_version" { type = string }
variable "multi_az" { type = bool }
variable "backup_retention_period" { type = number }
variable "deletion_protection" { type = bool }
variable "final_snapshot_identifier" { type = string }
variable "tags" {
  type    = map(string)
  default = {}
}
